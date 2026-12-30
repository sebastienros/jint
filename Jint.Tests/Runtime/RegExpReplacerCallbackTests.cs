#nullable enable

using System.Text;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

/// <summary>
/// A replacer function over a script <c>RegExp</c> is called from registers when the match has no groups object and at
/// most one capture and the function binds its parameters to fixed slots, and with a new argument array otherwise; the
/// subject it is handed is one string for the whole call. Which of the two serves a callback is invisible by design, so
/// every group here pins an answer a script gets either way: a script runs once as it is and once with the debugger
/// attached, where every callback takes the array, unless its group says why the debugger would change its meaning.
/// https://tc39.es/ecma262/#sec-regexp.prototype-@@replace
/// <para>
/// The scripted cases carry what Node 26 answers for the same script, with every code unit above ASCII written as
/// <c>\uXXXX</c>.
/// </para>
/// </summary>
public class RegExpReplacerCallbackTests
{
    private const string Describe = "const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); ";

    private static Engine CreateEngine(bool debugger) => new(options => options.Debugger.Enabled = debugger);

    private static void AssertBothLanes(string script, string expected)
    {
        AsciiOnly(CreateEngine(debugger: false).Evaluate(script).ToString()).Should().Be(expected);
        AsciiOnly(CreateEngine(debugger: true).Evaluate(script).ToString()).Should().Be(expected, "with the debugger attached");
    }

    private static string AsciiOnly(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c < 0x7f)
            {
                builder.Append(c);
            }
            else
            {
                builder.Append("\\u").Append(((int) c).ToString("x4"));
            }
        }

        return builder.ToString();
    }

    // ---- captures against declared parameters

    [TestCase(0, 0,
        """["[]-[].[]",["","",""]]""")]
    [TestCase(0, 1,
        """["[string a1]-[string b2].[string c]",["string a1","string b2","string c"]]""")]
    [TestCase(0, 2,
        """["[string a1,number 0]-[string b2,number 3].[string c,number 6]",["string a1,number 0","string b2,number 3","string c,number 6"]]""")]
    [TestCase(0, 3,
        """["[string a1,number 0,string a1-b2.c]-[string b2,number 3,string a1-b2.c].[string c,number 6,string a1-b2.c]",["string a1,number 0,string a1-b2.c","string b2,number 3,string a1-b2.c","string c,number 6,string a1-b2.c"]]""")]
    [TestCase(0, 4,
        """["[string a1,number 0,string a1-b2.c,u]-[string b2,number 3,string a1-b2.c,u].[string c,number 6,string a1-b2.c,u]",["string a1,number 0,string a1-b2.c,u","string b2,number 3,string a1-b2.c,u","string c,number 6,string a1-b2.c,u"]]""")]
    [TestCase(0, 5,
        """["[string a1,number 0,string a1-b2.c,u,u]-[string b2,number 3,string a1-b2.c,u,u].[string c,number 6,string a1-b2.c,u,u]",["string a1,number 0,string a1-b2.c,u,u","string b2,number 3,string a1-b2.c,u,u","string c,number 6,string a1-b2.c,u,u"]]""")]
    [TestCase(1, 0,
        """["[]-[].[]",["","",""]]""")]
    [TestCase(1, 1,
        """["[string a1]-[string b2].[string c]",["string a1","string b2","string c"]]""")]
    [TestCase(1, 2,
        """["[string a1,string 1]-[string b2,string 2].[string c,u]",["string a1,string 1","string b2,string 2","string c,u"]]""")]
    [TestCase(1, 3,
        """["[string a1,string 1,number 0]-[string b2,string 2,number 3].[string c,u,number 6]",["string a1,string 1,number 0","string b2,string 2,number 3","string c,u,number 6"]]""")]
    [TestCase(1, 4,
        """["[string a1,string 1,number 0,string a1-b2.c]-[string b2,string 2,number 3,string a1-b2.c].[string c,u,number 6,string a1-b2.c]",["string a1,string 1,number 0,string a1-b2.c","string b2,string 2,number 3,string a1-b2.c","string c,u,number 6,string a1-b2.c"]]""")]
    [TestCase(1, 5,
        """["[string a1,string 1,number 0,string a1-b2.c,u]-[string b2,string 2,number 3,string a1-b2.c,u].[string c,u,number 6,string a1-b2.c,u]",["string a1,string 1,number 0,string a1-b2.c,u","string b2,string 2,number 3,string a1-b2.c,u","string c,u,number 6,string a1-b2.c,u"]]""")]
    [TestCase(2, 0,
        """["[]-[].[]",["","",""]]""")]
    [TestCase(2, 1,
        """["[string a1]-[string b2].[string c]",["string a1","string b2","string c"]]""")]
    [TestCase(2, 2,
        """["[string a1,string a]-[string b2,string b].[string c,string c]",["string a1,string a","string b2,string b","string c,string c"]]""")]
    [TestCase(2, 3,
        """["[string a1,string a,string 1]-[string b2,string b,string 2].[string c,string c,u]",["string a1,string a,string 1","string b2,string b,string 2","string c,string c,u"]]""")]
    [TestCase(2, 4,
        """["[string a1,string a,string 1,number 0]-[string b2,string b,string 2,number 3].[string c,string c,u,number 6]",["string a1,string a,string 1,number 0","string b2,string b,string 2,number 3","string c,string c,u,number 6"]]""")]
    [TestCase(2, 5,
        """["[string a1,string a,string 1,number 0,string a1-b2.c]-[string b2,string b,string 2,number 3,string a1-b2.c].[string c,string c,u,number 6,string a1-b2.c]",["string a1,string a,string 1,number 0,string a1-b2.c","string b2,string b,string 2,number 3,string a1-b2.c","string c,string c,u,number 6,string a1-b2.c"]]""")]
    public void ACallbackOfAnyArityIsHandedTheArgumentsOfItsMatch(int captures, int parameters, string expected)
    {
        var pattern = captures switch
        {
            0 => @"/[a-z]\d?/g",
            1 => @"/[a-z](\d)?/g",
            _ => @"/([a-z])(\d)?/g",
        };
        var names = string.Join(", ", Enumerable.Range(0, parameters).Select(i => $"p{i}"));
        var script = Describe + "const log = []; const r = 'a1-b2.c'.replace(" + pattern + ", function (" + names + ") { var seen = d(" + names
                     + "); log.push(seen); return '[' + seen + ']'; }); JSON.stringify([r, log])";

        AssertBothLanes(script, expected);
    }

    // ---- callbacks the register lane does not take

    // an arguments object
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function () { return '[' + d(...arguments) + ']'; }); JSON.stringify([r])""",
        """["[string a1,string 1,number 0,string a1-b2.c]-[string b2,string 2,number 3,string a1-b2.c].[string c,u,number 6,string a1-b2.c]"]""")]
    // an arguments object beside a declared parameter
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m) { return '[' + m + ':' + arguments.length + ':' + d(arguments[3]) + ']'; }); JSON.stringify([r])""",
        """["[a1:4:string a1-b2.c]-[b2:4:string a1-b2.c].[c:4:string a1-b2.c]"]""")]
    // arguments kept across matches, each its own
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const kept = []; 'a1-b2.c'.replace(/[a-z](\d)?/g, function () { kept.push(arguments); return ''; }); JSON.stringify(kept.map(a => d(...a)))""",
        """["string a1,string 1,number 0,string a1-b2.c","string b2,string 2,number 3,string a1-b2.c","string c,u,number 6,string a1-b2.c"]""")]
    // a rest parameter
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const kept = []; const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m, ...rest) { kept.push(rest); return '[' + m + ']'; }); JSON.stringify([r, kept.map(a => d(...a))])""",
        """["[a1]-[b2].[c]",["string 1,number 0,string a1-b2.c","string 2,number 3,string a1-b2.c","u,number 6,string a1-b2.c"]]""")]
    // only a rest parameter
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const r = 'a1-b2.c'.replace(/[a-z]\d?/g, (...rest) => '[' + d(...rest) + ']'); JSON.stringify([r])""",
        """["[string a1,number 0,string a1-b2.c]-[string b2,number 3,string a1-b2.c].[string c,number 6,string a1-b2.c]"]""")]
    // default parameters
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m, c = 'none', i, s, x = d(i, s)) { return '[' + d(m, c, x) + ']'; }); JSON.stringify([r])""",
        """["[string a1,string 1,string number 0,string a1-b2.c]-[string b2,string 2,string number 3,string a1-b2.c].[string c,string none,string number 6,string a1-b2.c]"]""")]
    // a default that reads arguments
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m, c, i, s = arguments.length) { return '[' + s + ']'; }); JSON.stringify([r])""",
        """["[a1-b2.c]-[a1-b2.c].[a1-b2.c]"]""")]
    // destructured parameters
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function ({ length }, [x, y] = 'zw') { return '[' + length + x + y + ']'; }); JSON.stringify([r])""",
        """["[21undefined]-[22undefined].[1zw]"]""")]
    // duplicate parameter names, the last one wins
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z]\d?/g, function (a, a) { return '[' + a + ']'; }); JSON.stringify([r])""",
        """["[0]-[3].[6]"]""")]
    // a direct eval in a sloppy function
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m) { return '[' + eval('arguments[2]') + eval('m') + eval('arguments.length') + ']'; }); JSON.stringify([r])""",
        """["[0a14]-[3b24].[6c4]"]""")]
    // a direct eval in a strict function
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m) { 'use strict'; return '[' + eval('arguments[2]') + eval('m') + eval('arguments.length') + ']'; }); JSON.stringify([r])""",
        """["[0a14]-[3b24].[6c4]"]""")]
    // a direct eval in an arrow
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, (m, c) => eval('`[${m}${c}]`')); JSON.stringify([r])""",
        """["[a11]-[b22].[cundefined]"]""")]
    // a function declaration in the body
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m, c, i) { function at() { return i; } return '[' + at() + ']'; }); JSON.stringify([r])""",
        """["[0]-[3].[6]"]""")]
    // a leaf function of no parameters
    [TestCase("""let n = 0; const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function () { return 'k'; }); JSON.stringify([r])""",
        """["k-k.k"]""")]
    // an arrow of no parameters
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, () => 'k'); JSON.stringify([r])""",
        """["k-k.k"]""")]
    // a bound function
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (x, m, c, i) { return this.open + x + d(m, c, i) + ']'; }.bind({ open: '[' }, '>')); JSON.stringify([r])""",
        """["[>string a1,string 1,number 0]-[>string b2,string 2,number 3].[>string c,u,number 6]"]""")]
    // a proxy of a function
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const seen = []; const fn = new Proxy(function (m, c) { return '[' + m + ']'; }, { apply(target, thisArg, args) { seen.push(args); return Reflect.apply(target, thisArg, args); } }); const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, fn); JSON.stringify([r, seen.map(a => d(...a))])""",
        """["[a1]-[b2].[c]",["string a1,string 1,number 0,string a1-b2.c","string b2,string 2,number 3,string a1-b2.c","string c,u,number 6,string a1-b2.c"]]""")]
    // a proxy with no trap
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, new Proxy(function (m, c, i) { return '[' + i + ']'; }, {})); JSON.stringify([r])""",
        """["[0]-[3].[6]"]""")]
    // a built-in function
    [TestCase("""JSON.stringify(['a1-b2.c'.replace(/[a-z]/g, String.prototype.toUpperCase.call.bind(String.prototype.toUpperCase))])""",
        """["A1-B2.C"]""")]
    // an async function answers with its promise
    [TestCase("""const seen = []; const r = 'a1-b2'.replace(/[a-z](\d)?/g, async function (m, c) { seen.push(m + c); return m; }); JSON.stringify([r, seen])""",
        """["[object Promise]-[object Promise]",["a11","b22"]]""")]
    // an async arrow too
    [TestCase("""const seen = []; const r = 'a1-b2'.replace(/[a-z]\d/g, async (m) => { seen.push(m); return m; }); JSON.stringify([r, seen])""",
        """["[object Promise]-[object Promise]",["a1","b2"]]""")]
    // a generator function answers with its generator, not yet run
    [TestCase("""const seen = []; const r = 'a1-b2'.replace(/[a-z](\d)?/g, function* (m, c) { seen.push(m + c); return m; }); JSON.stringify([r, seen])""",
        """["[object Generator]-[object Generator]",[]]""")]
    // an async generator likewise
    [TestCase("""const seen = []; const r = 'a1-b2'.replace(/[a-z]\d/g, async function* (m) { seen.push(m); }); JSON.stringify([r, seen])""",
        """["[object AsyncGenerator]-[object AsyncGenerator]",[]]""")]
    // the generators hold the arguments of their own match
    [TestCase("""const made = []; 'a1-b2'.replace(/[a-z](\d)?/g, function (m, c, i) { const g = (function* () { yield m + c + i; })(); made.push(g); return ''; }); JSON.stringify(made.map(g => g.next().value))""",
        """["a110","b223"]""")]
    // a class constructor is not callable, and the matches were all found first
    [TestCase("""let e1; try { 'a1b2'.replace(/[a-z](\d)/g, class C { constructor(m) {} }); } catch (e) { e1 = e.constructor.name; } JSON.stringify([e1, RegExp.lastMatch, RegExp.$1])""",
        """["TypeError","b2","2"]""")]
    public void ACallbackThatCanReachItsArgumentsAnotherWayIsHandedAllOfThem(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- callbacks the register lane takes

    // no parameters and a local
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function () { var x = 'k'; return x; }); JSON.stringify([r])""",
        """["k-k.k"]""")]
    // locals, a hoisted var and a let in its dead zone
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m) { var seen = typeof v; var v = 1; let t; try { later; let later = 1; } catch (e) { t = e.constructor.name; } return '[' + m + seen + t + v + ']'; }); JSON.stringify([r])""",
        """["[a1undefinedReferenceError1]-[b2undefinedReferenceError1].[cundefinedReferenceError1]"]""")]
    // a parameter written to
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m, c, i) { m = m.toUpperCase(); c += '!'; i *= 10; return m + c + i; }); JSON.stringify([r])""",
        """["A11!0-B22!30.Cundefined!60"]""")]
    // a parameter redeclared as a var
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m, c) { var m; var c = c || '-'; return m + c; }); JSON.stringify([r])""",
        """["a11-b22.c-"]""")]
    // closures keep the arguments of their own match
    [TestCase("""const kept = []; 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m, c, i, s) { kept.push(() => m + c + i + s); return ''; }); JSON.stringify(kept.map(f => f()))""",
        """["a110a1-b2.c","b223a1-b2.c","cundefined6a1-b2.c"]""")]
    // closures over one parameter of several
    [TestCase("""const kept = []; 'a1-b2.c'.replace(/[a-z](\d)?/g, (m, c, i) => { kept.push(function () { return c; }); return ''; }); JSON.stringify(kept.map(f => String(f())))""",
        """["1","2","undefined"]""")]
    // this in a sloppy function is the global object
    [TestCase("""const r = 'ab'.replace(/./g, function (m) { return this === globalThis; }); JSON.stringify([r])""",
        """["truetrue"]""")]
    // this in a strict function is undefined
    [TestCase("""const r = 'ab'.replace(/./g, function (m) { 'use strict'; return this === undefined; }); JSON.stringify([r])""",
        """["truetrue"]""")]
    // an arrow keeps the this it was made with
    [TestCase("""const o = { tag: 'o', run() { return 'ab'.replace(/./g, m => this.tag + m); } }; JSON.stringify([o.run()])""",
        """["oaob"]""")]
    // new.target is undefined
    [TestCase("""const r = 'ab'.replace(/./g, function (m) { return new.target === undefined ? m : '?'; }); JSON.stringify([r])""",
        """["ab"]""")]
    // a method with super
    [TestCase("""const base = { f(x) { return '<' + x + '>'; } }; const o = { __proto__: base, m(x) { return super.f(x); } }; JSON.stringify(['ab'.replace(/./g, o.m)])""",
        """["<a><b>"]""")]
    // a static method of a class
    [TestCase("""class C { static wrap(m, i) { return '<' + m + i + '>'; } } JSON.stringify(['ab'.replace(/./g, C.wrap)])""",
        """["<a0><b1>"]""")]
    // a function made by the Function constructor
    [TestCase("""const f = new Function('m', 'c', 'i', 's', 'return m + c + i + s.length;'); JSON.stringify(['a1-b2.c'.replace(/[a-z](\d)?/g, f)])""",
        """["a1107-b2237.cundefined67"]""")]
    // a strict function ending in a tail call
    [TestCase("""function up(x) { 'use strict'; return x.toUpperCase(); } const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m) { 'use strict'; return up(m); }); JSON.stringify([r])""",
        """["A1-B2.C"]""")]
    // a strict arrow whose body is a tail call
    [TestCase("""'use strict'; const up = x => x.toUpperCase(); JSON.stringify(['a1-b2.c'.replace(/[a-z](\d)?/g, m => up(m))])""",
        """["A1-B2.C"]""")]
    // one function used by two replaces in turn
    [TestCase("""const f = function (m, i) { return m + i; }; JSON.stringify(['ab'.replace(/./g, f), 'x1'.replace(/(\d)/g, f), 'cd'.replace(/./, f)])""",
        """["a0b1","x11","c0d"]""")]
    public void ACallbackServedFromRegistersBehavesAsAnyOther(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- names that need the engine without the debugger

    // arguments named by a nested arrow
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m) { return '[' + (() => d(arguments[1], arguments[2]))() + ']'; }); JSON.stringify([r])""",
        """["[string 1,number 0]-[string 2,number 3].[u,number 6]"]""")]
    // an arrow kept past the call still reads its own match
    [TestCase("""const kept = []; 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m) { kept.push(() => arguments[2]); return ''; }); JSON.stringify(kept.map(f => f()))""",
        """[0,3,6]""")]
    // a direct eval in a nested arrow
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (m) { 'use strict'; return '[' + (() => eval('arguments[2]'))() + ']'; }); JSON.stringify([r])""",
        """["[0]-[3].[6]"]""")]
    // a parameter called arguments
    [TestCase("""const r = 'a1-b2.c'.replace(/[a-z](\d)?/g, function (arguments) { return '[' + arguments + ']'; }); JSON.stringify([r])""",
        """["[a1]-[b2].[c]"]""")]
    public void ANameAnotherBindingCouldAnswerIsTheCallbacksOwn(string script, string expected)
    {
        // With the debugger attached every function gets an arguments object of its own, arrows and functions with a
        // parameter of that name included, so these read that one. That is the debugger's doing, not the replacer's lane.
        AsciiOnly(CreateEngine(debugger: false).Evaluate(script).ToString()).Should().Be(expected);
    }

    // ---- a groups object, or more than one capture

    // named groups come last
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); const r = 'on 2026-12-22.'.replace(/(?<y>\d{4})-(?<mo>\d\d)-(?<dd>\d\d)/g, function (m, y, mo, dd, i, s, g) { return d(m, y, mo, dd, i, s) + ';' + Object.keys(g).join('|') + ';' + Object.getPrototypeOf(g) + ';' + g.dd; }); JSON.stringify([r])""",
        """["on string 2026-12-22,string 2026,string 12,string 22,number 3,string on 2026-12-22.;y|mo|dd;null;22."]""")]
    // one named group and one parameter
    [TestCase("""JSON.stringify(['a1b2'.replace(/(?<n>\d)/g, m => '<' + m + '>')])""",
        """["a<1>b<2>"]""")]
    // one named group read through the fourth argument
    [TestCase("""JSON.stringify(['a1b2'.replace(/(?<n>\d)/g, (m, n, i, s, g) => '<' + g.n + n + i + '>')])""",
        """["a<111>b<223>"]""")]
    // a named group that took no part
    [TestCase("""JSON.stringify(['abxb'.replace(/(?<x>x)?b/g, (m, x, i, s, g) => '<' + typeof x + typeof g.x + ('x' in g) + '>')])""",
        """["a<undefinedundefinedtrue><stringstringtrue>"]""")]
    // duplicate names
    [TestCase("""JSON.stringify(['ab'.replace(/(?<x>a)|(?<x>b)/g, (m, a, b, i, s, g) => '<' + a + b + g.x + '>')])""",
        """["<aundefineda><undefinedbb>"]""")]
    // a groups object per match
    [TestCase("""const kept = []; 'ab'.replace(/(?<x>.)/g, (m, x, i, s, g) => { kept.push(g); return m; }); JSON.stringify([kept[0] === kept[1], kept.map(g => g.x)])""",
        """[false,["a","b"]]""")]
    // two captures, one taking no part
    [TestCase("""const d = (...a) => a.map(v => v === undefined ? 'u' : typeof v + ' ' + v).join(); JSON.stringify(['a-b'.replace(/(a)|(b)/g, function (m, a, b, i, s) { return '[' + d(m, a, b, i, s) + ']'; })])""",
        """["[string a,string a,u,number 0,string a-b]-[string b,u,string b,number 2,string a-b]"]""")]
    // three captures and few parameters
    [TestCase("""JSON.stringify(['abcabc'.replace(/(a)(b)(c)/g, (m, a) => a + m)])""",
        """["aabcaabc"]""")]
    // ten captures
    [TestCase("""JSON.stringify(['abcdefghij'.replace(/(a)(b)(c)(d)(e)(f)(g)(h)(i)(j)/, (...a) => a.join())])""",
        """["abcdefghij,a,b,c,d,e,f,g,h,i,j,0,abcdefghij"]""")]
    public void NamedGroupsAndSeveralCapturesArriveAsTheyDid(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- the returned value

    // primitives
    [TestCase("""const values = [1.5, -0, undefined, null, true, 10n, NaN, '']; let n = 0; const r = 'abcdefgh'.replace(/./g, function (m) { return values[n++]; }); JSON.stringify([r])""",
        """["1.50undefinednulltrue10NaN"]""")]
    // objects
    [TestCase("""const values = [[1, 2], {}, { valueOf() { return 'no'; } }, new Number(7)]; let n = 0; const r = 'abcd'.replace(/(.)/g, function (m, c) { return values[n++]; }); JSON.stringify([r])""",
        """["1,2[object Object][object Object]7"]""")]
    // toString runs between the calls
    [TestCase("""const log = []; let n = 0; const r = 'abc'.replace(/./g, function (m) { const k = n++; log.push('call' + k); return { toString() { log.push('toString' + k); return m.toUpperCase(); }, valueOf() { log.push('valueOf' + k); return 'no'; } }; }); JSON.stringify([r, log])""",
        """["ABC",["call0","toString0","call1","toString1","call2","toString2"]]""")]
    // a symbol is a TypeError after the first call
    [TestCase("""let n = 0, e1; try { 'abc'.replace(/./g, function (m) { n++; return Symbol(m); }); } catch (e) { e1 = e.constructor.name; } JSON.stringify([e1, n])""",
        """["TypeError",1]""")]
    // a toString that throws stops the replace
    [TestCase("""let n = 0, e1; try { 'abc'.replace(/./g, function (m) { n++; return { toString() { throw new RangeError('no ' + m); } }; }); } catch (e) { e1 = e.message; } JSON.stringify([e1, n])""",
        """["no a",1]""")]
    // a toString that runs a replace of its own
    [TestCase("""const r = 'abc'.replace(/./g, function (m, i) { return { toString: () => 'xy'.replace(/./g, (m2, i2) => m + i + m2 + i2) }; }); JSON.stringify([r])""",
        """["a0x0a0y1b1x0b1y1c2x0c2y1"]""")]
    public void WhatACallbackReturnsIsConvertedAfterEachCall(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- statics, lastIndex and the regexp as the callback sees them

    // the statics name the last match
    [TestCase("""const seen = []; 'a1b2c3!'.replace(/([a-z])(\d)/g, function (m) { seen.push([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input].join()); return m; }); JSON.stringify(seen)""",
        """["c,3,c3,3,a1b2,!,a1b2c3!","c,3,c3,3,a1b2,!,a1b2c3!","c,3,c3,3,a1b2,!,a1b2c3!"]""")]
    // and of a pattern without captures
    [TestCase("""const seen = []; 'abc!'.replace(/[a-z]/g, function (m) { seen.push([RegExp.lastMatch, RegExp.leftContext, RegExp.rightContext].join()); return m; }); JSON.stringify(seen)""",
        """["c,ab,!","c,ab,!","c,ab,!"]""")]
    // statics a callback changed stay changed
    [TestCase("""const seen = []; 'abc'.replace(/./g, function (m) { seen.push(RegExp.lastMatch); /q(q)/.exec('xqq'); return m; }); JSON.stringify([seen, RegExp.lastMatch, RegExp.$1])""",
        """[["c","qq","qq"],"qq","q"]""")]
    // lastIndex is zero in a global replace and keeps what is written
    [TestCase("""const re = /./g; re.lastIndex = 2; const seen = []; const r = 'abc'.replace(re, function (m) { seen.push(re.lastIndex); re.lastIndex = 7; return m; }); JSON.stringify([r, seen, re.lastIndex])""",
        """["abc",[0,7,7],7]""")]
    // lastIndex is left alone by a non-global replace
    [TestCase("""const re = /./; re.lastIndex = 5; const seen = []; const r = 'abc'.replace(re, function (m) { seen.push(re.lastIndex); return '-'; }); JSON.stringify([r, seen, re.lastIndex])""",
        """["-bc",[5],5]""")]
    // the same regexp run by the callback
    [TestCase("""const re = /[a-z](\d)/g; const seen = []; const r = 'a1b2'.replace(re, function (m, c) { seen.push(re.lastIndex); seen.push(String(re.exec('z9'))); seen.push(re.lastIndex); return c; }); JSON.stringify([r, seen, re.lastIndex])""",
        """["12",[0,"z9,9",2,2,"null",0],0]""")]
    // a callback that recompiles the pattern
    [TestCase("""const re = /a/g; const r = 'aaa'.replace(re, function (m, i) { re.compile('z', 'g'); return i; }); JSON.stringify([r, re.source])""",
        """["012","z"]""")]
    // every match is found before a call that throws
    [TestCase("""let e1; try { 'abc'.replace(/./g, function (m) { throw new Error(RegExp.lastMatch + m); }); } catch (e) { e1 = e.message; } JSON.stringify([e1])""",
        """["ca"]""")]
    public void AllMatchesAreFoundBeforeTheFirstCall(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- re-entrant and recursive replaces

    // the same regexp and function inside themselves
    [TestCase("""const re = /\(((?:[^()]|\([^()]*\))*)\)/g; function f(m, inner) { return '[' + inner.replace(re, f) + ']'; } JSON.stringify(['(a(b)c)(d)'.replace(re, f)])""",
        """["[a[b]c][d]"]""")]
    // parameters survive the inner calls
    [TestCase("""let depth = 0; function f(m, i, s) { if (depth < 3) { depth++; const inner = 'pq'.replace(/./g, f); depth--; return m + i + s + '(' + inner + ')'; } return m + i + s; } JSON.stringify(['ab'.replace(/./g, f)])""",
        """["a0ab(p0pq(p0pq(p0pqq1pq)q1pq(p0pqq1pq))q1pq(p0pq(p0pqq1pq)q1pq(p0pqq1pq)))b1ab(p0pq(p0pq(p0pqq1pq)q1pq(p0pqq1pq))q1pq(p0pq(p0pqq1pq)q1pq(p0pqq1pq)))"]""")]
    // direct recursion on the capture
    [TestCase("""JSON.stringify(['abcd'.replace(/(.+)/, function f(m, c) { return c.length > 1 ? c.replace(/^.(.+)$/, f) + m : m; })])""",
        """["cdbcdabcdabcd"]""")]
    // a replace inside a replace over the outer arguments
    [TestCase("""JSON.stringify(['ab'.replace(/./g, function (m, i) { const inner = 'xy'.replace(/./g, function (m2, i2) { return m2 + i2 + m + i; }); return m + i + '(' + inner + ')'; })])""",
        """["a0(x0a0y1a0)b1(x0b1y1b1)"]""")]
    // the same regexp from inside, without nesting the text
    [TestCase("""const re = /(\d)/g; let n = 0; const r = '1-2-3'.replace(re, function (m, c, i) { const own = n++ < 3 ? '9 9'.replace(re, (m2, c2, i2) => c2 + i2) : ''; return c + i + own; }); JSON.stringify([r])""",
        """["1090 92-2290 92-3490 92"]""")]
    // a replace nested until the text is stable
    [TestCase("""function render(t) { let out = t; do { t = out; out = t.replace(/\{([^{}]*)\}/g, (m, inner) => '<' + inner + '>'); } while (out !== t); return out; } JSON.stringify([render('{a{b{c}}}{d}')])""",
        """["<a<b<c>>><d>"]""")]
    public void ACallbackMayReplaceAgainWhileItsOwnReplaceRuns(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- a callback that throws

    // after some matches
    [TestCase("""let e1; try { 'abc'.replace(/./g, function (m) { if (m === 'b') throw new Error('boom ' + m); return m; }); } catch (e) { e1 = e.message; } JSON.stringify([e1, RegExp.lastMatch, 'abc'.replace(/./g, function (m, i) { return i; })])""",
        """["boom b","c","012"]""")]
    // over a long subject
    [TestCase("""const S = 'ab'.repeat(500); let n = 0, e1; try { S.replace(/b/g, function (m, i) { if (++n === 100) throw new Error('boom ' + i); return m; }); } catch (e) { e1 = e.message; } const r = S.replace(/(b)/g, function (m, c) { return c.toUpperCase(); }); JSON.stringify([e1, n, r === 'aB'.repeat(500)])""",
        """["boom 199",100,true]""")]
    // from an inner replace, caught by the outer callback
    [TestCase("""const r = 'abc'.replace(/./g, function (m) { try { return 'xy'.replace(/./g, function (m2) { if (m2 === 'y') throw m + m2; return m2; }); } catch (e) { return '<' + e + '>'; } }); JSON.stringify([r])""",
        """["<ay><by><cy>"]""")]
    public void AThrowingCallbackLeavesTheNextReplaceIntact(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- sticky, unicode, empty and non-global matches

    // empty matches
    [TestCase("""JSON.stringify(['abc'.replace(/x*/g, function (m, i) { return '<' + m + i + '>'; })])""",
        """["<0>a<1>b<2>c<3>"]""")]
    // empty matches with a capture that took no part
    [TestCase("""JSON.stringify(['axb'.replace(/(x)?/g, function (m, c, i) { return '<' + typeof c + i + '>'; })])""",
        """["<undefined0>a<string1><undefined2>b<undefined3>"]""")]
    // an empty capture that did take part
    [TestCase("""JSON.stringify(['ab'.replace(/(x*)/g, function (m, c, i) { return '<' + typeof c + c.length + i + '>'; })])""",
        """["<string00>a<string01>b<string02>"]""")]
    // empty matches by code point under u
    [TestCase("""JSON.stringify(['\u{1F600}a'.replace(/(?:)/gu, function (m, i) { return '<' + i + '>'; })])""",
        """["<0>\ud83d\ude00<2>a<3>"]""")]
    // empty matches by code unit without u
    [TestCase("""JSON.stringify(['\u{1F600}a'.replace(/(?:)/g, function (m, i) { return '<' + i + '>'; })])""",
        """["<0>\ud83d<1>\ude00<2>a<3>"]""")]
    // a whole pair under u
    [TestCase("""JSON.stringify(['a\u{1F600}b'.replace(/(.)/gu, function (m, c, i) { return '<' + c + c.length + i + '>'; })])""",
        """["<a10><\ud83d\ude0021><b13>"]""")]
    // a whole pair under v
    [TestCase("""JSON.stringify(['a\u{1F600}b'.replace(/./gv, function (m, i) { return '<' + m.length + i + '>'; })])""",
        """["<10><21><13>"]""")]
    // a capture that took no part
    [TestCase("""JSON.stringify(['abxb'.replace(/(x)?b/g, function (m, c, i) { return '<' + typeof c + i + '>'; })])""",
        """["a<undefined1><string2>"]""")]
    // a single-character match beyond ASCII
    [TestCase("""JSON.stringify(['\u00e9\u00e8'.replace(/(.)/g, function (m, c) { return m + c; })])""",
        """["\u00e9\u00e9\u00e8\u00e8"]""")]
    // a lookbehind
    [TestCase("""JSON.stringify(['abab'.replace(/(?<=a)(b)?/g, function (m, c, i) { return '<' + c + i + '>'; })])""",
        """["a<b1>a<b3>"]""")]
    // non-global with a capture
    [TestCase("""JSON.stringify(['xxabab'.replace(/(a)b/, function (m, c, i, s) { return '<' + m + c + i + s + '>'; })])""",
        """["xx<aba2xxabab>ab"]""")]
    // non-global without one
    [TestCase("""JSON.stringify(['xxabab'.replace(/ab/, function (m, i, s) { return '<' + m + i + s + '>'; })])""",
        """["xx<ab2xxabab>ab"]""")]
    // a sticky replace at lastIndex
    [TestCase("""const re = /(a)/y; re.lastIndex = 1; const r = 'aaa'.replace(re, function (m, c, i) { return '<' + i + '>'; }); JSON.stringify([r, re.lastIndex])""",
        """["a<1>a",2]""")]
    // a sticky global replace stops at the gap
    [TestCase("""JSON.stringify(['aaba'.replace(/(a)/gy, function (m, c, i) { return '<' + i + '>'; })])""",
        """["<0><1>ba"]""")]
    // ignoring case
    [TestCase("""JSON.stringify(['aAbB'.replace(/(a)/gi, function (m, c, i) { return c + i; })])""",
        """["a0A1bB"]""")]
    public void StickyUnicodeEmptyAndNonGlobalMatches(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- the subject argument

    // a String object is handed on as its string
    [TestCase("""const S = new String('abc'); JSON.stringify([RegExp.prototype[Symbol.replace].call(/b/g, S, function (m, i, s) { return typeof s + (s === S) + s; }), String.prototype.replace.call(S, /(b)/, (m, c, i, s) => typeof s)])""",
        """["astringfalseabcc","astringc"]""")]
    // a number
    [TestCase("""JSON.stringify([RegExp.prototype[Symbol.replace].call(/2/g, 123, function (m, i, s) { return typeof s + s.length; })])""",
        """["1string33"]""")]
    // an object is converted once
    [TestCase("""let n = 0; const o = { toString() { n++; return 'abab'; } }; const seen = []; const r = RegExp.prototype[Symbol.replace].call(/b/g, o, function (m, i, s) { seen.push(typeof s + s); return i; }); JSON.stringify([r, seen, n])""",
        """["a1a3",["stringabab","stringabab"],1]""")]
    // a subject the callback appends to
    [TestCase("""let t = 'a'; for (let k = 0; k < 4; k++) t += 'b'; const seen = []; const r = t.replace(/b/g, function (m, i, s) { t += 'z'; seen.push(s); return s.length; }); JSON.stringify([r, t, seen])""",
        """["a5555","abbbbzzzz",["abbbb","abbbb","abbbb","abbbb"]]""")]
    // a concatenated subject
    [TestCase("""const t = 'ab'.repeat(300) + 'cd'.repeat(300); let same = true; const r = t.replace(/(d)/g, function (m, c, i, s) { same = same && s === t; return c; }); JSON.stringify([r === t, same])""",
        """[true,true]""")]
    // a sliced subject
    [TestCase("""const t = ('x' + 'ab'.repeat(600) + 'x').slice(1, -1); let same = true; const r = t.replace(/b/g, function (m, i, s) { same = same && s === t && s.length === 1200; return m; }); JSON.stringify([r === t, same])""",
        """[true,true]""")]
    public void TheSubjectArgumentIsAStringWhateverTheCallWasGiven(string script, string expected)
    {
        AssertBothLanes(script, expected);
    }

    // ---- a host's callbacks and strings

    [TestCase("/[a-z]/g", "a,0,a1b2c|b,2,a1b2c|c,4,a1b2c")]
    [TestCase(@"/[a-z](\d)?/g", "a1,1,0,a1b2c|b2,2,2,a1b2c|c,undefined,4,a1b2c")]
    [TestCase(@"/([a-z])(\d)?/g", "a1,a,1,0,a1b2c|b2,b,2,2,a1b2c|c,c,undefined,4,a1b2c")]
    public void AHostFunctionMayKeepEveryArgumentArrayItIsHanded(string pattern, string expected)
    {
        var kept = new List<JsValue[]>();
        var engine = new Engine();
        engine.SetValue("host", new ClrFunction(engine, "host", (_, arguments) =>
        {
            kept.Add(arguments);
            return JsString.Empty;
        }));

        engine.Evaluate($"'a1b2c'.replace({pattern}, host)");

        kept.Distinct().Should().HaveCount(3, "each match has an array of its own");
        string.Join("|", kept.Select(arguments => string.Join(",", arguments.Select(x => x.ToString())))).Should().Be(expected);
    }

    [Test]
    public void AHostDelegateIsCalledAsAnyCallback()
    {
        var engine = new Engine();
        engine.SetValue("host", new Func<string, int, string, string>((match, index, input) => $"<{match}{index}:{input}>"));

        engine.Evaluate("'a-b'.replace(/[a-z]/g, host)").AsString().Should().Be("<a0:a-b>-<b2:a-b>");
    }

    [TestCase(3)]
    [TestCase(1000)]
    public void AHostExceptionLeavesTheNextReplaceIntact(int repeats)
    {
        var engine = new Engine();
        engine.SetValue("S", string.Concat(Enumerable.Repeat("ab", repeats)));
        engine.SetValue("host", new Func<string, string>(match => match == "b" ? throw new InvalidOperationException("from the host") : match));

        var act = () => engine.Evaluate("S.replace(/[ab]/g, host)");

        act.Should().ThrowExactly<InvalidOperationException>().WithMessage("from the host");
        engine.Evaluate("S.replace(/b/g, function (m, i) { return 'B'; })").AsString().Should().Be(string.Concat(Enumerable.Repeat("aB", repeats)));
    }

    [Test]
    public void AHostStringSubjectReachesACallbackAsAStringOfItsText()
    {
        var received = new List<JsValue>();
        var engine = new Engine();
        engine.SetValue("S", new HostText("abab"));
        engine.SetValue("host", new ClrFunction(engine, "host", (_, arguments) =>
        {
            received.Add(arguments[2]);
            return arguments[0];
        }));

        engine.Evaluate("S.replace(/b/g, host)").AsString().Should().Be("abab");

        received.Should().HaveCount(2);
        foreach (var input in received)
        {
            input.ToString().Should().Be("abab");
            input.Should().NotBeOfType<HostText>("a host's string subclass is not handed back in place of the text");
        }
    }

    // ---- the result's buffer

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(255)]
    [TestCase(256)]
    [TestCase(257)]
    [TestCase(258)]
    [TestCase(511)]
    [TestCase(512)]
    [TestCase(513)]
    [TestCase(4096)]
    [TestCase(65537)]
    public void AFunctionOrTemplateReplaceIsExactOverASubjectOfAnyLength(int length)
    {
        // Subjects either side of the length a result starts on the stack up to, with replacements that shrink the
        // subject, keep its length and outgrow it, through a callback in registers, one handed an array and a template.
        const string Long = "<<<<<<<<>>>>>>>>";
        const string Script = """
            const results = [];
            for (const [none, one, two] of [[/-/g, /(-)/g, /(-)()/g], [/-/, /(-)/, /(-)()/]]) {
                for (const to of ['', '=', '<<<<<<<<>>>>>>>>']) {
                    results.push(S.replace(none, function (m, i) { return to; }));
                    results.push(S.replace(one, function (m, c) { return to; }));
                    results.push(S.replace(two, function (m, c, d) { return to; }));
                    results.push(S.replace(two, '$2' + to));
                }
            }
            results;
            """;

        var subject = string.Concat(Enumerable.Repeat("a-", (length + 1) / 2)).Substring(0, length);
        var first = subject.IndexOf('-');
        string Once(string to) => first < 0 ? subject : subject.Substring(0, first) + to + subject.Substring(first + 1);

        string[] answers =
        [
            subject.Replace("-", ""), subject.Replace("-", "="), subject.Replace("-", Long),
            Once(""), Once("="), Once(Long),
        ];
        var expected = answers.SelectMany(x => Enumerable.Repeat(x, 4)).ToArray();

        foreach (var debugger in new[] { false, true })
        {
            var engine = CreateEngine(debugger);
            engine.SetValue("S", subject);

            engine.Evaluate(Script).AsArray().Select(x => x.AsString()).Should().Equal(expected);
        }
    }

    [TestCase(300)]
    [TestCase(100_000)]
    public void AReplaceWithACallbackThatFindsNothingReturnsTheSubject(int length)
    {
        var engine = new Engine();
        engine.SetValue("S", new string('a', length));

        engine.Evaluate("let n = 0; const f = function (m) { n++; return m; }; [S.replace(/b/g, f) === S, S.replace(/(b)/, f) === S, n].join()")
            .AsString().Should().Be("true,true,0");
    }

    [Test]
    public void ReplacesNestedInACallbackOverALongSubjectEachKeepTheirOwnResult()
    {
        const string Script = """
            const S = 'ab'.repeat(400);
            let depth = 0;
            const inner = [];
            function f(m, i) {
                if (i === 1 && depth < 3) {
                    depth++;
                    inner.push(S.replace(/b/g, f));
                    depth--;
                }
                return m.toUpperCase() + (i === 1 ? '.'.repeat(2000) : '');
            }
            const outer = S.replace(/b/g, f);
            [outer === 'aB' + '.'.repeat(2000) + 'aB'.repeat(399), inner.length, inner.every(x => x === outer)].join();
            """;

        new Engine().Evaluate(Script).AsString().Should().Be("true,3,true");
    }

    // ---- constraints and errors

    [Test]
    public void ACallbackInRegistersMeetsTheConstraintsAsOftenAsOneHandedAnArray()
    {
        const int Matches = 25_000;

        int Checks(string callback)
        {
            var constraint = new CountingConstraint();
            var engine = new Engine(options => options.AddConstraint(constraint));
            engine.Execute($"var S = 'a'.repeat({Matches});");

            constraint.Count = 0;
            engine.Execute($"S.replace(/a/g, {callback})");
            return constraint.Count;
        }

        var fromRegisters = Checks("function (m) { return m; }");
        var fromArray = Checks("function (m, ...rest) { return m; }");

        fromRegisters.Should().Be(fromArray);
        // the search and the replacement each check every Engine.ConstraintCheckInterval matches
        fromRegisters.Should().BeGreaterThanOrEqualTo(2 * (Matches / Engine.ConstraintCheckInterval));
    }

    [Test]
    public void AStatementLimitStopsACallbackAtTheSameMatchInEitherLane()
    {
        static double CallsBeforeTheLimit(string callback)
        {
            var engine = new Engine(options => options.LimitStatements(500));
            engine.Execute("var n = 0, S = 'a'.repeat(2000);");

            var act = () => engine.Execute($"S.replace(/a/g, {callback})");

            act.Should().ThrowExactly<StatementsCountOverflowException>();
            return engine.Evaluate("n").AsNumber();
        }

        var fromRegisters = CallsBeforeTheLimit("function (m) { n++; return m; }");

        fromRegisters.Should().BeInRange(100, 500);
        CallsBeforeTheLimit("function (m, ...rest) { n++; return m; }").Should().Be(fromRegisters);
    }

    [Test]
    public void AThrowFromACallbackIsReportedAtTheSamePlaceByBothLanes()
    {
        const string Script = """
            function thrower(m, i) { throw new Error('at ' + m + i); }
            function run() { return 'a-b'.replace(/b/g, thrower); }
            run();
            """;

        static string Report(bool debugger)
        {
            var exception = (JavaScriptException) Caught.Exception(() => CreateEngine(debugger).Execute(Script))!;
            return $"{exception.Message}\n{exception.Location}\n{exception.JavaScriptStackTrace}";
        }

        var report = Report(debugger: false);

        report.Should().StartWith("at b2\n");
        report.Should().Be(Report(debugger: true));
    }

    private sealed class HostText : LazyJsString
    {
        private readonly string _text;

        public HostText(string text) : base(text.Length) => _text = text;

        protected override string Materialize() => _text;
    }

    private sealed class CountingConstraint : Constraint
    {
        public int Count;

        public override void Check() => Count++;

        public override void Reset()
        {
        }
    }
}
