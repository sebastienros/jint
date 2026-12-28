#nullable enable

using Jint.Runtime.Debugger;

namespace Jint.Tests.Runtime;

/// <summary>
/// A scope can gain a name after code has read through it: a sloppy direct eval declares one
/// (https://tc39.es/ecma262/#sec-evaldeclarationinstantiation), and an assignment puts back a variable which
/// <c>delete</c> removed while its right-hand side ran
/// (https://tc39.es/ecma262/#sec-declarative-environment-records-setmutablebinding-n-v-s, step 1). A read site that
/// remembered how it got past the scope while the name was missing must find the name afterwards, however the site was
/// warmed and in whatever scope it runs.
/// </summary>
/// <remarks>
/// The expected values are those of the specification. Node 26 agrees on every value that a read returns, except where a
/// case says otherwise: V8 resolves the target of an assignment again after the right-hand side, so it writes to the outer
/// variable instead of putting the deleted one back.
/// </remarks>
public class LateBindingTests
{
    // An assignment that deletes its own target first
    [Theory]
    [InlineData("eval(\"var y = 'inner'\"); const read = () => y; y = (delete y, read() + ' back'); return read();", "global back", TestDisplayName = "one read while the name is gone")]
    [InlineData("eval(\"var y = 'inner'\"); const out = [], read = () => y; y = (delete y, out.push(read(), read(), read()), 'back'); out.push(read(), read()); return out.join();", "global,global,global,back,back", TestDisplayName = "several reads from one scope")]
    [InlineData("eval(\"var y = 'inner'\"); const out = [], read = () => { for (let k = 0; k < 3; k++) { const own = k; out.push(y); } }; y = (delete y, read(), 'back'); read(); return out.join();", "global,global,global,back,back,back", TestDisplayName = "reads in a loop with a scope of its own")]
    [InlineData("eval(\"var y = 'inner'\"); const out = [], read = n => { var own = n; out.push(y); if (n > 0) { read(n - 1); } }; y = (delete y, read(2), 'back'); read(1); return out.join();", "global,global,global,back,back", TestDisplayName = "reads in a recursive function")]
    [InlineData("eval(\"var y = 'inner'\"); const read = () => y; y += (delete y, read(), read(), ' back'); return read() + ',' + y;", "inner back,inner back", TestDisplayName = "compound assignment")]
    [InlineData("eval(\"var y = 1\"); const read = () => y; y = { valueOf() { delete y; read(); read(); return 5; } }; y++; return String(read());", "6", TestDisplayName = "update")]
    [InlineData("eval(\"var y = 'inner'\"); const read = () => y; [y = (delete y, read() + ',' + read())] = []; return read();", "global,global", TestDisplayName = "destructuring")]
    [InlineData("var y = 'outer'; return (function () { eval(\"var y = 'inner'\"); const out = [], read = () => y; y = (delete y, out.push(read(), read()), 'back'); out.push(read()); return out.join(); })() + ',' + y;", "outer,outer,back,outer", TestDisplayName = "a variable of an enclosing function; V8 writes to it")]
    [InlineData("return (function (a = eval(\"var y = 'param'\"), read = () => y, b = (y = (delete y, read() + read() + ' back'))) { return read() + ',' + b; })();", "globalglobal back,globalglobal back", TestDisplayName = "the scope of the parameters")]
    [InlineData("eval(\"var y = 'inner'\"); const read = () => y, del = () => { delete y; }; return (function () { 'use strict'; try { y = (del(), read() + read()); } catch (e) { return e.name + ',' + read(); } })();", "ReferenceError,global", TestDisplayName = "strict code; V8 writes to the global")]
    [InlineData("eval(\"var y = 'inner'\"); const write = v => { for (let i = 0; i < 2; i++) { y = v + i; } }; y = (delete y, write('gone'), 'back'); const back = y; write('here'); return back + ',' + y + ',' + globalThis.y;", "back,here1,gone1", TestDisplayName = "writes; V8 writes to the global")]
    // The same, read by an activation, an object or a coroutine that is new each time
    [InlineData("eval(\"var y = 'inner'\"); const make = () => () => y; y = (delete y, make()(), make()(), make()(), 'back'); return make()();", "back", TestDisplayName = "a new closure for each read")]
    [InlineData("eval(\"var y = 'inner'\"); const kept = [], make = () => { const own = () => y; kept.push(own); return own(); }; y = (delete y, make(), make(), make(), 'back'); return make() + ',' + kept.map(read => read()).join();", "back,back,back,back,back", TestDisplayName = "closures that outlive the call that made them")]
    [InlineData("eval(\"var y = 'inner'\"); const out = [], read = function* () { let own = 1; out.push(y); yield own; out.push(y); }; y = (delete y, [...read()], [...read()], 'back'); [...read()]; return out.join();", "global,global,global,global,back,back", TestDisplayName = "a generator")]
    [InlineData("eval(\"var y = 'inner'\"); const out = [], read = async () => { let own = 1; out.push(y); }; y = (delete y, read(), read(), read(), 'back'); read(); return out.join();", "global,global,global,back", TestDisplayName = "an async function")]
    [InlineData("eval(\"var y = 'inner'\"); const read = n => { switch (n) { case 1: let own = n; return y; } }; y = (delete y, read(1), read(1), read(1), 'back'); return read(1);", "back", TestDisplayName = "a switch block")]
    [InlineData("eval(\"var y = 'inner'\"); class C { field = y; } y = (delete y, new C(), new C(), new C(), 'back'); return new C().field;", "back", TestDisplayName = "a class field")]
    [InlineData("eval(\"var y = 'inner'\"); const make = () => v => { y = v; }; y = (delete y, make()('gone'), make()('gone'), make()('gone'), 'back'); make()('here'); return y + ',' + globalThis.y;", "here,gone", TestDisplayName = "a write by a new closure; V8 writes to the global")]
    // Declared by eval
    [InlineData("eval(\"var y = 'inner'\"); const read = () => y, out = [read()]; delete y; out.push(read(), read()); eval(\"var y = 'again'\"); out.push(read()); return out.join();", "inner,global,global,again", TestDisplayName = "eval declares the name again")]
    [InlineData("const read = () => typeof y === 'function' ? 'function' : y, out = [read(), read()]; eval('function y() {}'); out.push(read()); delete y; out.push(read(), read()); return out.join();", "global,global,function,global,global", TestDisplayName = "eval declares a function")]
    [InlineData("const out = [], read = () => String(y); out.push(read(), read()); try { throw 'c'; } catch (y) { eval(\"var y = 'v'\"); out.push(y, read()); } out.push(read()); return out.join();", "global,global,v,undefined,undefined", TestDisplayName = "eval declares the name of a catch parameter")]
    // Annex B: https://tc39.es/ecma262/#sec-functiondeclarationinstantiation, the step for block-level functions
    [InlineData("const read = () => typeof f, out = [read(), read()]; { function f() {} } out.push(read()); return out.join();", "undefined,undefined,function", TestDisplayName = "function in a block")]
    [InlineData("const read = () => typeof f, out = [read(), read()]; if (true) function f() {} out.push(read()); return out.join();", "undefined,undefined,function", TestDisplayName = "function as the body of an if")]
    [InlineData("const read = () => typeof f, out = [read(), read()]; eval('out.push(read()); { function f() {} } out.push(read());'); delete f; out.push(read(), read()); eval('{ function f() {} }'); out.push(read()); return out.join();", "string,string,undefined,function,string,string,function", TestDisplayName = "eval declares a function in a block")]
    [InlineData("const read = () => typeof f, out = []; eval('delete f; out.push(read(), read()); { function f() {} } out.push(read());'); return out.join();", "string,string,function", TestDisplayName = "function in a block of eval code, deleted before it is evaluated")]
    [InlineData("const read = () => typeof f, out = []; eval('delete f; out.push(read(), read()); if (true) function f() {} out.push(read());'); return out.join();", "string,string,function", TestDisplayName = "function as the body of an if in eval code, deleted before it is evaluated")]
    // Names of a function that are bound before the code that could read them runs
    [InlineData("return (function (read = () => { try { return y; } catch (e) { return e.name; } }, b = [read(), read()].join(), { y } = { y: 'own' }) { return b + ',' + read(); })();", "ReferenceError,ReferenceError,own", TestDisplayName = "a later parameter")]
    [InlineData("return (function (read = () => y, b = [read(), read()].join()) { var y = 'own'; return b + ',' + read() + ',' + y; })();", "global,global,global,own", TestDisplayName = "a variable of the body, read from the parameters")]
    [InlineData("var f = 'v'; { let f = 1; eval('if (true) function f() {}'); } return typeof f;", "string", TestDisplayName = "function as the body of an if in eval code, under a block that declares the name")]
    [InlineData("var f = 'v'; { let f = 1; eval('{ function f() {} }'); } return typeof f;", "string", TestDisplayName = "function in a block of eval code, under a block that declares the name")]
    // Scopes that are new each time
    [InlineData("const out = [], read = () => y; for (var i = 0; i < 3; i++) { try { throw 'c' + i; } catch (y) { const inner = () => y; out.push(read(), inner()); } } out.push(read()); return out.join();", "global,c0,global,c1,global,c2,global", TestDisplayName = "catch parameter")]
    [InlineData("const out = [], read = () => y; for (var i = 0; i < 2; i++) { try { throw ['c' + i]; } catch ([y]) { const inner = () => y; out.push(read(), inner()); } } return out.join();", "global,c0,global,c1", TestDisplayName = "destructured catch parameter")]
    [InlineData("const read = () => y, out = [read()], C = class y { static s = [read(), typeof y].join(); }; out.push(C.s, read()); return out.join();", "global,global,function,global", TestDisplayName = "name of a class expression")]
    // `undefined` has a cache of its own, which validates nothing on a read
    [InlineData("eval('var undefined = 1'); const read = () => undefined; undefined = (delete undefined, read(), read(), 2); return String(read());", "2", TestDisplayName = "undefined, put back; V8 writes to the global")]
    [InlineData("eval('var undefined = 1'); const read = () => undefined, out = [read()]; delete undefined; out.push(String(read()), String(read())); eval('var undefined = 3'); out.push(read()); return out.join();", "1,undefined,undefined,3", TestDisplayName = "undefined, declared by eval again")]
    public void AReadFindsANameThatEntersTheScopeLater(string body, string expected)
    {
        var script = $$"""
            globalThis.y = 'global';
            globalThis.f = 'global';
            (function () { {{body}} })();
            """;

        // From source, then three times from one syntax tree, whose read sites the runs before have warmed.
        new Engine().Evaluate(script).AsString().Should().Be(expected);
        var engine = new Engine();
        var prepared = Engine.PrepareScript(script);
        for (var round = 0; round < 3; round++)
        {
            engine.Evaluate(prepared).AsString().Should().Be(expected, $"round {round}");
        }
    }

    /// <summary>
    /// A module's own names are there from the start, in their temporal dead zone
    /// (https://tc39.es/ecma262/#sec-source-text-module-record-initialize-environment), also those of a default export.
    /// </summary>
    [Theory]
    [InlineData("export default class C {}", TestDisplayName = "default export")]
    [InlineData("export class C {}", TestDisplayName = "named export")]
    [InlineData("class C {}", TestDisplayName = "no export")]
    public void AModuleClassShadowsTheGlobalFromTheStart(string declaration)
    {
        var engine = new Engine();
        engine.SetValue("C", "global");
        engine.Modules.Add("m", $$"""
            const out = [], read = () => { try { return typeof C; } catch (e) { return e.name; } };
            out.push(read(), read());
            {{declaration}}
            out.push(read(), read());
            export const seen = out.join();
            """);

        engine.Modules.Import("m").Get("seen").AsString().Should().Be("ReferenceError,ReferenceError,function,function");
    }

    /// <summary>
    /// The debugger adds a name to the scope where the script is paused only through a direct eval. A declaration that it
    /// evaluates itself is not instantiated, so it writes to the variable that is in scope. No specification covers either,
    /// but what the script reads when it goes on must not depend on whether it has read the name before.
    /// </summary>
    [Theory]
    [InlineData("eval(\"var y = 'debugger'\")", "debugger,debugger,global", TestDisplayName = "eval adds the name to the paused scope")]
    [InlineData("let y = 'debugger'", "debugger,debugger,debugger", TestDisplayName = "let adds no name and writes to the global")]
    [InlineData("const y = 'debugger'", "debugger,debugger,debugger", TestDisplayName = "const adds no name and writes to the global")]
    [InlineData("var y = 'debugger'", "debugger,debugger,debugger", TestDisplayName = "var adds no name and writes to the global")]
    [InlineData("y = 'debugger'", "debugger,debugger,debugger", TestDisplayName = "an assignment writes to the global")]
    public void AWarmSiteSeesWhatTheDebuggerEvaluated(string code, string expected)
    {
        AtBreak("", code).Should().Be(expected);
        AtBreak("read(); read(); read();", code).Should().Be(expected);
    }

    private static string AtBreak(string warmUp, string code)
    {
        var engine = new Engine(options =>
        {
            options.Debugger.Enabled = true;
            options.Debugger.StatementHandling = DebuggerStatementHandling.Script;
        });
        engine.Debugger.Break += (_, _) =>
        {
            engine.Debugger.Evaluate(code);
            return StepMode.None;
        };

        return engine.Evaluate($$"""
            globalThis.y = 'global';
            (function () { const read = () => { for (let k = 0; k < 2; k++) { const own = y; if (k === 1) { return own; } } }; {{warmUp}} debugger; return read() + ',' + read() + ',' + globalThis.y; })()
            """).AsString();
    }

    /// <summary>
    /// The other side of the rule: a name that is part of every activation is not a late one, although the environment
    /// that receives it may be a reused one that a path has passed. Otherwise each call would end every path in the engine.
    /// </summary>
    [Theory]
    [InlineData("function h(n) { var s = 0; for (let i = 0; i < 2; i++) { const own = i; s += limit + own; } return s + arguments.length; }", TestDisplayName = "arguments object")]
    [InlineData("function h(n) { var s = 0; for (let i = 0; i < 2; i++) { const own = i; s += limit + own; } var [a, b] = [1, 2]; return s + a; }", TestDisplayName = "destructuring")]
    [InlineData("function h({ p }, q = 1) { var s = 0; for (let i = 0; i < 2; i++) { const own = i; s += limit + own; } return s + q; }", TestDisplayName = "parameter expressions")]
    [InlineData("function h(n) { var s = 0; { function inner() { return limit; } s += inner(); } for (let i = 0; i < 2; i++) { const own = i; s += limit + own; } return s; }", TestDisplayName = "function in a block")]
    [InlineData("function h(n) { function inner() { var own = 1; return limit + own; } return inner() + inner(); }", TestDisplayName = "inner function")]
    [InlineData("function h(n) { try { throw 1; } catch (e) { const g = () => e + limit; return g(); } }", TestDisplayName = "catch parameter")]
    public void ACallDoesNotEndTheRememberedPaths(string function)
    {
        var engine = new Engine();
        engine.Execute("var limit = 1; " + function);
        engine.Execute("for (var i = 0; i < 5; i++) { h({ p: 1 }); }");
        var epoch = engine._envBindingInjectionEpoch;

        engine.Execute("for (var i = 0; i < 20; i++) { h({ p: 1 }); }");

        engine._envBindingInjectionEpoch.Should().Be(epoch);
    }
}
