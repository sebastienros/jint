namespace Jint.Tests.Runtime;

/// <summary>
/// Annex B's "Block-Level Function Declarations Web Legacy Compatibility Semantics" - the Normative
/// Optional step of https://tc39.es/ecma262/#sec-functiondeclarationinstantiation and its
/// EvalDeclarationInstantiation / GlobalDeclarationInstantiation siblings. A sloppy-mode function
/// declared in a Block, CaseClause or DefaultClause also gets a var binding in the enclosing variable
/// environment, and that binding is <em>assigned when the declaration is evaluated</em>, not when the
/// block is entered.
/// </summary>
public class AnnexBBlockFunctionTests
{
    [Test]
    public void TheVarAliasIsUndefinedUntilTheDeclarationIsEvaluated()
    {
        var engine = new Engine();

        // Jint used to write the alias from BlockDeclarationInstantiation, i.e. at block entry, which
        // made the name visible one or more statements too early. Inside the block the name resolves to
        // the block's own binding, so the var alias is observed through a closure made before it.
        engine.Evaluate("(function(){ var probe = function(){ return typeof f; }; var seen; { seen = probe(); function f(){} } return seen + ',' + probe(); })()")
            .AsString().Should().Be("undefined,function");
    }

    [Test]
    public void TheVarAliasTakesTheBlockBindingsCurrentValueNotTheDeclarationsOwn()
    {
        var engine = new Engine();

        // Both declarations are instantiated at block entry, last one winning, so BOTH evaluations
        // assign the second function - inside the block and after it.
        engine.Evaluate("(function(){ { function f(){ return 1; } function f(){ return 2; } } return f(); })()")
            .AsNumber().Should().Be(2);
        engine.Evaluate("(function(){ var seen = []; { seen.push(f()); function f(){ return 1; } seen.push(f()); function f(){ return 2; } seen.push(f()); } seen.push(f()); return seen.join(','); })()")
            .AsString().Should().Be("2,2,2,2");
    }

    [Test]
    public void TheVarAliasIsWrittenToTheVariableEnvironmentNotThroughTheScopeChain()
    {
        var engine = new Engine();

        // Inside `with`, the LexicalEnvironment resolves `f` on the with object, but the alias goes to
        // the running VariableEnvironment, so the with object's property is untouched.
        engine.Evaluate("var o = { f: 'string-f' }; with (o) { function f(){ return 'fun-f'; } } o.f + ',' + f();")
            .AsString().Should().Be("string-f,fun-f");
    }

    [Test]
    public void TheGlobalVarAliasExistsBeforeTheDeclarationIsEvaluated()
    {
        var engine = new Engine();

        // GlobalDeclarationInstantiation creates it with CreateGlobalVarBinding(F, false).
        engine.Evaluate("var o = {}; with (o) { var d = Object.getOwnPropertyDescriptor(this, 'f'); function f(){} } String(d.value) + ',' + d.writable + ',' + d.enumerable + ',' + d.configurable;")
            .AsString().Should().Be("undefined,true,true,false");
    }

    [Test]
    public void ABlockFunctionNamedArgumentsAssignsOverTheArgumentsObject()
    {
        var engine = new Engine();

        // The eligibility condition is "paramNames does not contain funcName" - paramNames, not
        // paramBindings, so the implicit `arguments` binding does not disqualify the name. Only the
        // creation of a NEW var binding is skipped for it; the assignment still runs.
        engine.Evaluate("(function(){ var before = typeof arguments; { function arguments(){} } return before + ',' + typeof arguments; })()")
            .AsString().Should().Be("object,function");
        engine.Evaluate("(function(x){ { function arguments(){} } return typeof arguments; })()")
            .AsString().Should().Be("function");
        engine.Evaluate("(function(..._){ { function arguments(){} } return typeof arguments; })()")
            .AsString().Should().Be("function");
    }

    [Test]
    public void AFormalParameterNamedArgumentsStillBlocksTheAlias()
    {
        var engine = new Engine();

        // The other half of the same condition: here paramNames really does contain the name.
        engine.Evaluate("(function(arguments){ { function arguments(){} } return typeof arguments; })()")
            .AsString().Should().Be("undefined");
        engine.Evaluate("(function(...arguments){ { function arguments(){} } return typeof arguments; })()")
            .AsString().Should().Be("object");
        engine.Evaluate("(function(f){ { function f(){} } return f; })(1)").AsNumber().Should().Be(1);
        engine.Evaluate("(function(...f){ { function f(){} } return f[0]; })(1)").AsNumber().Should().Be(1);
    }

    [Test]
    public void ALabelledBlockFunctionIsScopedToTheBlockAndStillGetsTheAlias()
    {
        var engine = new Engine();

        // Annex B.3.1 legalizes `l: function f(){}` in sloppy code and every web implementation gives
        // it the same treatment as the unlabelled form. Jint used to hoist it to the enclosing var
        // scope outright, so the block's own binding was missing.
        engine.Evaluate("(function(){ var seen; { seen = f(); l: function f(){ return 1; } } return seen + ',' + f(); })()")
            .AsString().Should().Be("1,1");
        engine.Evaluate("(function(){ { function f(){ return 1; } l0: l: function f(){ return 2; } } return f(); })()")
            .AsNumber().Should().Be(2);
    }

    [Test]
    public void ALabelledFunctionAtTheTopLevelOfAFunctionBodyStillHoists()
    {
        var engine = new Engine();

        // TopLevelVarScopedDeclarations sees through the label, so this one is an ordinary hoisted
        // function declaration - callable before its own statement.
        engine.Evaluate("(function(){ var seen = f(); l: function f(){ return 1; } return seen; })()")
            .AsNumber().Should().Be(1);
    }

    [Test]
    public void ACaseClauseFunctionGetsTheAliasWhenItsClauseIsReached()
    {
        var engine = new Engine();

        // As for a Block: the whole CaseBlock's declarations are instantiated on entry, so the alias is
        // what distinguishes "reached" from "not reached" and is observed through an outside closure.
        engine.Evaluate("(function(){ var probe = function(){ return typeof f; }; var seen; switch (1) { case 1: seen = probe(); case 2: function f(){} } return seen + ',' + probe(); })()")
            .AsString().Should().Be("undefined,function");
        engine.Evaluate("(function(){ var probe = function(){ return typeof f; }; switch (1) { case 1: break; case 2: function f(){} } return probe(); })()")
            .AsString().Should().Be("undefined");
    }

    [Test]
    public void ALexicalDeclarationOfTheSameNameSuppressesTheAlias()
    {
        var engine = new Engine();

        // "replacing the FunctionDeclaration with a VariableStatement ... would not produce any Early
        // Errors" - a global lexical declaration of the name makes that replacement an early error, so
        // GlobalDeclarationInstantiation creates no global var binding and nothing is assigned.
        engine.Evaluate("let f; { function f(){} } typeof Object.getOwnPropertyDescriptor(this, 'f');")
            .AsString().Should().Be("undefined");

        // control: the same shape without the lexical declaration does create the property
        new Engine().Evaluate("{ function f(){} } typeof Object.getOwnPropertyDescriptor(this, 'f');")
            .AsString().Should().Be("object");
    }

    [Test]
    public void AnEvalIntroducedAliasSurvivesADeleteOfTheBindingItCreated()
    {
        var engine = new Engine();

        // EvalDeclarationInstantiation settles eligibility once, up front. The var binding it creates
        // is deletable, so deleting it before the block runs must not turn the alias off - the
        // assignment recreates it (SetMutableBinding on a missing sloppy binding).
        engine.Evaluate("(function(){ eval('var seen = (delete q); { function q(){ return 1; } }'); return seen + ',' + q(); })()")
            .AsString().Should().Be("true,1");
    }

    [Test]
    public void AnEvalAliasTargetsTheVariableEnvironmentThroughAWith()
    {
        var engine = new Engine();

        engine.Evaluate(
            """
            (function f() {
              function g() { return 'outer-g'; }
              var o = { g: function () { return 'with-g'; } };
              with (o) {
                eval('{ function g() { return "eval-g"; } }');
              }
              return g() + ',' + o.g();
            })()
            """).AsString().Should().Be("eval-g,with-g");
    }

    [Test]
    public void ADestructuredCatchParameterSuppressesTheEvalAlias()
    {
        var engine = new Engine();

        // B.3.4 exempts only a simple BindingIdentifier catch parameter, so `catch ({ f })` makes the
        // VariableStatement replacement an early error and the extension is not observed at all.
        engine.Evaluate("(function(){ eval('try { throw {}; } catch ({ f }) {{ function f(){} }}'); return typeof f; })()")
            .AsString().Should().Be("undefined");

        // ...while a simple one does not.
        engine.Evaluate("(function(){ eval('try { throw 1; } catch (f) {{ function f(){} }}'); return typeof f; })()")
            .AsString().Should().Be("function");
    }

    [Test]
    public void AStrictBlockFunctionGetsNoAlias()
    {
        var engine = new Engine();

        engine.Evaluate("(function(){ 'use strict'; { function f(){} } return typeof f; })()")
            .AsString().Should().Be("undefined");
    }

    [Test]
    public void AScriptWhoseOnlyDeclarationIsABlockFunctionStillGetsTheGlobalAlias()
    {
        var engine = new Engine();

        // No top-level var, let or function: global declaration instantiation must still create the
        // Annex B var binding, from a plain source and from a prepared script alike.
        engine.Execute("{ function f(){} }");
        engine.Evaluate("typeof f").AsString().Should().Be("function");

        engine.Execute(Engine.PrepareScript("{ function g(){} }"));
        engine.Evaluate("typeof g").AsString().Should().Be("function");
    }

    [Test]
    public void AStrictScriptWhoseOnlyDeclarationIsABlockFunctionGetsNoGlobalAlias()
    {
        // Guards the strict half of the same early exit, through a directive and through Options.Strict.
        var engine = new Engine();
        engine.Execute("'use strict'; { function f(){} }");
        engine.Evaluate("typeof f").AsString().Should().Be("undefined");

        var strictEngine = new Engine(options => options.Strict = true);
        strictEngine.Execute("{ function g(){} }");
        strictEngine.Evaluate("typeof g").AsString().Should().Be("undefined");
    }

    [Test]
    public void AGeneratorOrAsyncBlockDeclarationGetsNoAlias()
    {
        var engine = new Engine();

        // B.3.2 covers FunctionDeclaration only.
        engine.Evaluate("(function(){ { function* f(){} } return typeof f; })()").AsString().Should().Be("undefined");
        engine.Evaluate("(function(){ { async function f(){} } return typeof f; })()").AsString().Should().Be("undefined");
    }

    /// <summary>
    /// GlobalDeclarationInstantiation and EvalDeclarationInstantiation decide which functions are copied before the code
    /// runs. The copy then puts back a variable that the code has deleted, as SetMutableBinding of an object environment
    /// does (https://tc39.es/ecma262/#sec-object-environment-records-setmutablebinding-n-v-s). Node 26 gives the same values.
    /// </summary>
    [TestCase("(0, eval)('delete f; { function f() {} } typeof f')", "function", TestName = "{m}(block, indirect eval)")]
    [TestCase("(0, eval)('delete f; if (true) function f() {} typeof f')", "function", TestName = "{m}(if, indirect eval)")]
    [TestCase("eval('delete f; { function f() {} } typeof f')", "function", TestName = "{m}(block, direct eval)")]
    [TestCase("eval('delete f; if (true) function f() {} typeof f')", "function", TestName = "{m}(if, direct eval)")]
    [TestCase("eval('delete f; switch (1) { case 1: function f() {} } typeof f')", "function", TestName = "{m}(case clause)")]
    [TestCase("eval('{ function f() {} } typeof f')", "function", TestName = "{m}(block, nothing deleted)")]
    [TestCase("eval('if (true) function f() {} typeof f')", "function", TestName = "{m}(if, nothing deleted)")]
    [TestCase("globalThis.f = 1; eval('delete f; { function f() {} } typeof f')", "function", TestName = "{m}(a property that was there before)")]
    [TestCase("eval('delete f; { function f() {} }'); JSON.stringify(Object.getOwnPropertyDescriptor(globalThis, 'f'))", """{"writable":true,"enumerable":true,"configurable":true}""", TestName = "{m}(the attributes)")]
    [TestCase("var out = []; for (var i = 0; i < 4; i++) { (0, eval)('delete f; out.push(typeof f); { function f() {} } out.push(typeof f);'); } out.join()", "undefined,function,undefined,function,undefined,function,undefined,function", TestName = "{m}(one source several times)")]
    [TestCase("var out = []; eval('for (var i = 0; i < 2; i++) { delete f; out.push(typeof f); { function f() {} } out.push(typeof f); }'); out.join()", "undefined,function,undefined,function", TestName = "{m}(in a loop)")]
    [TestCase("eval(\"delete g; eval('{ function f() {} }'); { function g() {} } typeof f + typeof g\")", "functionfunction", TestName = "{m}(after a nested eval)")]
    [TestCase("var seen = []; Object.defineProperty(Object.prototype, 'f', { configurable: true, get() {}, set(v) { seen.push(typeof v); } }); eval('delete f; { function f() {} }'); seen.join() + ',' + Object.hasOwn(globalThis, 'f')", "function,false", TestName = "{m}(an inherited setter takes the function)")]
    [TestCase("eval('delete f; Object.preventExtensions(globalThis); { function f() {} }'); String('f' in globalThis)", "false", TestName = "{m}(but not on a global object that takes no properties)")]
    public void TheCopyPutsBackAGlobalVariableThatWasDeleted(string script, string expected)
    {
        EvaluateBothWays(script).Should().Be(expected);
    }

    [TestCase("delete f; { function f() {} } typeof f", TestName = "{m}(block)")]
    [TestCase("delete f; if (true) function f() {} typeof f", TestName = "{m}(if)")]
    public void TheCopyPutsBackAGlobalPropertyThatAScriptDeleted(string script)
    {
        var engine = new Engine();
        var prepared = Engine.PrepareScript(script);
        for (var round = 0; round < 3; round++)
        {
            engine.SetValue("f", 1);
            engine.Evaluate(prepared).AsString().Should().Be("function", $"round {round}");
        }
    }

    /// <summary>
    /// The other side of the same decision: a function whose place no variable statement could take, or that eval code
    /// declares under a scope with its name, is not copied, although a global variable of that name exists.
    /// </summary>
    [TestCase("var f = 'v'; { let f = 1; { function f() {} } } typeof f", "string", TestName = "{m}(under a let)")]
    [TestCase("var f = 'v'; { let f = 1; if (true) function f() {} } typeof f", "string", TestName = "{m}(if, under a let)")]
    [TestCase("var f = 'v'; try { throw { f: 1 }; } catch ({ f }) { { function f() {} } } typeof f", "string", TestName = "{m}(under a destructured catch parameter)")]
    [TestCase("var f = 'v'; try { throw 1; } catch (f) { { function f() {} } } typeof f", "function", TestName = "{m}(a simple catch parameter does not count)")]
    [TestCase("var f = 'v'; eval('{ let f = 1; { function f() {} } }'); typeof f", "string", TestName = "{m}(under a let of the eval code)")]
    [TestCase("var f = 'v'; eval('let f = 1; { function f() {} }'); typeof f", "string", TestName = "{m}(under a top-level let of the eval code)")]
    [TestCase("eval('let f = 1; { function f() {} }'); String('f' in globalThis)", "false", TestName = "{m}(and no variable is created)")]
    [TestCase("var f = 'v'; { let f = 1; eval('{ function f() {} }'); } typeof f", "string", TestName = "{m}(eval under a let)")]
    [TestCase("var f = 'v'; { let f = 1; eval('if (true) function f() {}'); } typeof f", "string", TestName = "{m}(if in eval, under a let)")]
    [TestCase("{ let f = 1; eval('{ function f() {} }'); } String('f' in globalThis)", "false", TestName = "{m}(eval under a let creates no variable)")]
    [TestCase("(function () { { let f = 1; eval('{ function f() {} }'); } try { return f; } catch (e) { return e.name; } })()", "ReferenceError", TestName = "{m}(eval under a let in a function creates no variable)")]
    [TestCase("var f = 'v'; { let f = 1; (0, eval)('{ function f() {} }'); } typeof f", "function", TestName = "{m}(an indirect eval does not see the let)")]
    [TestCase("var f = 'v'; try { throw 1; } catch (f) { eval('{ function f() {} }'); } typeof f", "function", TestName = "{m}(eval in a catch clause)")]
    [TestCase("with ({ f: 1 }) { eval('{ function f() {} }'); } typeof f", "function", TestName = "{m}(eval in a with)")]
    public void AFunctionThatIsNoVariableDoesNotOverwriteTheGlobalOne(string script, string expected)
    {
        EvaluateBothWays(script).Should().Be(expected);
    }

    /// <summary>
    /// A function in a block is copied only where a variable statement in its place would be no early error
    /// (https://tc39.es/ecma262/#sec-functiondeclarationinstantiation, the step for block-level functions). So
    /// every name that a scope around the block declares counts: one in a pattern, one in another clause of the same
    /// <c>switch</c>, one that is declared further down, and the name of any kind of function.
    /// </summary>
    [TestCase("{ let { f } = {}; { function f() {} } }", false)]
    [TestCase("{ let { a: f = 1 } = {}; { function f() {} } }", false)]
    [TestCase("{ let { ...f } = {}; { function f() {} } }", false)]
    [TestCase("{ let { a: { b: [, f] } } = { a: { b: [] } }; { function f() {} } }", false)]
    [TestCase("{ let [f] = []; { function f() {} } }", false)]
    [TestCase("{ let [f = 1] = []; { function f() {} } }", false)]
    [TestCase("{ const [...f] = []; { function f() {} } }", false)]
    [TestCase("{ let { f } = {}; if (true) function f() {} }", false)]
    [TestCase("{ let { f } = {}; { l: function f() {} } }", false)]
    [TestCase("{ let { f } = {}; { { function f() {} } } }", false)]
    [TestCase("{ { function f() {} } let f; }", false)]
    [TestCase("l: { let [f] = []; { function f() {} } }", false)]
    [TestCase("try { throw 1; } catch { let [f] = []; { function f() {} } }", false)]
    [TestCase("for (let { f } of [{}]) { function f() {} }", false)]
    [TestCase("for (let [f] = [1], i = 0; i < 1; i++) { function f() {} }", false)]
    [TestCase("for (let { length: f } in { a: 1 }) { function f() {} }", false)]
    [TestCase("switch (1) { case 0: let f; case 1: { function f() {} } }", false)]
    [TestCase("switch (1) { case 1: { function f() {} } break; case 2: let f; }", false)]
    [TestCase("switch (1) { case 1: { function f() {} } break; case 2: let [f] = []; }", false)]
    [TestCase("switch (1) { default: { function f() {} } break; case 2: class f {} }", false)]
    [TestCase("switch (1) { case 1: if (true) function f() {} break; case 2: const f = 1; }", false)]
    [TestCase("switch (1) { case 0: let f; default: switch (1) { case 1: function f() {} } }", false)]
    [TestCase("switch (1) { case 1: { function f() {} } break; case 2: function f() {} }", false)]
    [TestCase("switch (2) { case 1: function f() {} break; case 2: { function f() {} } }", false)]
    [TestCase("{ function* f() {} { function f() {} } }", false)]
    [TestCase("{ async function f() {} { function f() {} } }", false)]
    [TestCase("{ { function f() {} } async function* f() {} }", false)]
    [TestCase("{ { function f() {} } probe(); function f() {} }", false)]
    [TestCase("{ { function f() {} } probe(); l: m: function f() {} }", false)]
    [TestCase("{ if (true) function f() {} probe(); function f() {} }", false)]
    [TestCase("{ let { f: g } = {}; { function f() {} } }", true)]
    [TestCase("{ let { [String(f)]: g = f } = {}; { function f() {} } }", true)]
    [TestCase("{ let [g = function f() {}] = []; { function f() {} } }", true)]
    [TestCase("{ { let [f] = []; } { function f() {} } }", true)]
    [TestCase("{ let g = function () { let f; }; { function f() {} } }", true)]
    [TestCase("for (let [g] of [[]]) { function f() {} }", true)]
    [TestCase("for (var [i] of [[]]) { let g; { function f() {} } }", true)]
    [TestCase("try { throw 1; } catch (f) { let [g] = []; { function f() {} } }", true)]
    [TestCase("switch (1) { case 1: { function f() {} } break; case 2: let g; }", true)]
    [TestCase("switch (1) { case 1: { function f() {} } break; case 2: { let f; } }", true)]
    [TestCase("switch (1) { case 1: function f() {} case 2: function f() {} }", true)]
    [TestCase("switch (1) { case 1: { function f() {} } break; case 2: { function f() {} } }", true)]
    [TestCase("{ { function f() {} } { function f() {} } }", true)]
    [TestCase("{ l: function f() {} }", true)]
    public void AFunctionIsCopiedUnlessAScopeAroundItsBlockDeclaresTheName(string statements, bool copied)
    {
        const string Before = "var f = 'v', seen, probe = function () { seen = typeof f; }; ";
        var engine = new Engine();
        engine.SetValue("source", statements);

        var results = new[]
        {
            EvaluateBothWays(Before + statements + " seen || typeof f"),
            EvaluateBothWays("(function () { " + Before + statements + " return seen || typeof f; })()"),
            engine.Evaluate(Before + "eval(source); seen || typeof f").AsString(),
            engine.Evaluate("(function () { " + Before + "eval(source); return seen || typeof f; })()").AsString(),
        };

        results.Should().AllBe(copied ? "function" : "string", "in script code, function code, eval code and eval code in a function");
    }

    /// <summary>
    /// The outer block declares the name lexically, so the inner function could not be a variable statement either. V8
    /// copies it all the same and answers 2.
    /// </summary>
    [TestCase("{ function f() { return 1; } { function f() { return 2; } } } String(f())", TestName = "{m}(script)")]
    [TestCase("eval('{ function f() { return 1; } { function f() { return 2; } } } String(f())')", TestName = "{m}(eval)")]
    [TestCase("(function () { { function f() { return 1; } { function f() { return 2; } } } return String(f()); })()", TestName = "{m}(function)")]
    public void AFunctionInABlockOfAFunctionOfItsNameIsNotCopied(string script)
    {
        EvaluateBothWays(script).Should().Be("1");
    }

    [TestCase("{ function f() {} f = 5; function f() {} } typeof f", TestName = "{m}(script)")]
    [TestCase("eval('{ function f() {} f = 5; function f() {} } typeof f')", TestName = "{m}(eval)")]
    [TestCase("(function () { { function f() {} f = 5; function f() {} } return typeof f; })()", TestName = "{m}(function)")]
    [TestCase("(function () { return eval('{ function f() {} f = 5; function f() {} } typeof f'); })()", TestName = "{m}(eval in a function)")]
    public void EachOfTwoDeclarationsInOneBlockIsCopied(string script)
    {
        // Two functions of one name are allowed in a sloppy block. The second one copies what the block has by then.
        EvaluateBothWays(script).Should().Be("number");
    }

    [Test]
    public void TheDecisionBelongsToTheCodeThatRuns()
    {
        var engine = new Engine();
        engine.SetValue("nested", new Action(() => engine.Execute("{ function inner() {} }")));

        // What a host callback, a nested eval or a shadow realm runs in between has its own functions.
        engine.Evaluate("nested(); { function f() {} } typeof f + typeof inner").AsString().Should().Be("functionfunction");
        engine.Evaluate("eval('{ function g() {} }'); { function h() {} } typeof g + typeof h").AsString().Should().Be("functionfunction");
        engine.Evaluate("var r = new ShadowRealm().evaluate('delete i; { function i() {} } typeof i'); { function j() {} } r + typeof j + typeof i")
            .AsString().Should().Be("functionfunctionundefined");
        engine.Evaluate("try { eval('{ function k() {} } throw 1'); } catch {} { function l() {} } typeof k + typeof l").AsString().Should().Be("functionfunction");
    }

    /// <summary>
    /// The copy is an assignment to a variable of the global object. When the variable is gone by then, an assignment adds
    /// it again, but not to an object that is not extensible, and sloppy code goes on without an error
    /// (https://tc39.es/ecma262/#sec-object-environment-records-setmutablebinding-n-v-s). An assignment that a script
    /// writes takes the same way when its right side deletes the variable.
    /// </summary>
    [TestCase("gone = (delete globalThis.gone, Object.preventExtensions(globalThis), 2);", TestName = "{m}(assignment)")]
    [TestCase("gone += (delete globalThis.gone, Object.preventExtensions(globalThis), 2);", TestName = "{m}(compound assignment)")]
    [TestCase("(function () { gone = (delete globalThis.gone, Object.preventExtensions(globalThis), 2); })();", TestName = "{m}(assignment in a function)")]
    [TestCase("delete globalThis.gone; Object.preventExtensions(globalThis); gone = 2;", TestName = "{m}(gone before the assignment)")]
    public void AVariableThatIsGoneIsNotAddedToAGlobalObjectThatIsNotExtensible(string script)
    {
        EvaluateBothWays("globalThis.gone = 1; " + script + " String('gone' in globalThis)").Should().Be("false");
    }

    /// <summary>
    /// The decision is made for each run and kept on the engine, not on the script: a prepared script that runs again, on
    /// the same engine or on another one, copies its function each time.
    /// </summary>
    [TestCase("{ function f() { return 'copied'; } }", TestName = "{m}(block)")]
    [TestCase("if (true) function f() { return 'copied'; }", TestName = "{m}(if)")]
    [TestCase("switch (1) { case 1: function f() { return 'copied'; } }", TestName = "{m}(switch)")]
    [TestCase("eval(\"{ function f() { return 'copied'; } }\");", TestName = "{m}(eval)")]
    public void APreparedScriptCopiesItsFunctionInEachRun(string declaration)
    {
        var prepared = Engine.PrepareScript("var f = 'not copied'; " + declaration + " typeof f === 'function' ? f() : f");
        var first = new Engine();
        var second = new Engine();

        first.Evaluate(prepared).AsString().Should().Be("copied");
        first.Evaluate(prepared).AsString().Should().Be("copied", "the script runs again on the engine");
        second.Evaluate(prepared).AsString().Should().Be("copied", "another engine runs it");
        first.Evaluate(prepared).AsString().Should().Be("copied", "the first engine runs it once more");
    }

    [Test]
    public void APreparedScriptThatRunsInsideItselfCopiesItsFunctionInBothRuns()
    {
        var prepared = Engine.PrepareScript("""
            var depth = (globalThis.depth || 0) + 1, f = 'not copied';
            if (depth === 1) { again(); f = 'not copied'; }
            { function f() { return 'copied'; } }
            typeof f === 'function' ? f() : f
            """);
        var engine = new Engine();
        var other = new Engine();
        string inner = null;
        engine.SetValue("again", new Action(() => inner = engine.Evaluate(prepared).AsString() + ", " + other.Evaluate(prepared)));
        other.SetValue("again", new Action(() => { }));

        engine.Evaluate(prepared).AsString().Should().Be("copied");
        inner.Should().Be("copied, copied");
    }

    /// <summary>
    /// A host function that runs another script before the running code reaches its block function replaces the decision
    /// for as long as that script runs, however it ends. The function <c>outer</c> is still copied afterwards, and
    /// <c>blocked</c>, which is not copied in the outer code, does not become so because the other script copies a
    /// function of that name. What that script did not reach is never copied.
    /// </summary>
    [Test]
    public void AScriptThatAHostFunctionRunsLeavesTheDecisionOfTheRunningCodeAlone(
        [Values(
            "{ function outer() { return 'inner'; } } { function blocked() { return 'inner'; } }",
            "{ function outer() { return 'inner'; } } { function blocked() { return 'inner'; } } throw 'inner'; { function never() {} }",
            "let taken; { function never() {} }",
            "'use strict'; { function never() {} }",
            "var nothing;")] string inner,
        [Values("script", "eval", "function", "eval in a function")] string code,
        [Values] bool hostCatches)
    {
        var engine = new Engine();
        engine.Execute("let taken;");
        engine.SetValue("run", new Action(() =>
        {
            if (hostCatches)
            {
                Caught.Exception(() => engine.Execute(inner));
            }
            else
            {
                engine.Execute(inner);
            }
        }));

        const string Outer = """
            try { run(); } catch (e) { }
            { function outer() { return 'outer'; } }
            { let blocked = 1; { function blocked() { return 'outer'; } } }
            [typeof outer === 'function' ? outer() : 'not copied', typeof blocked === 'function' ? blocked() : 'not copied', typeof never].join();
            """;
        engine.SetValue("source", Outer);
        var result = engine.Evaluate(code switch
        {
            "script" => Outer,
            "eval" => "eval(source)",
            "function" => "(function () { " + Outer.Replace("[typeof outer", "return [typeof outer") + " })()",
            _ => "(function () { return eval(source); })()",
        });

        result.AsString().Should().Be("outer," + (inner.Contains("blocked") ? "inner" : "not copied") + ",undefined");
        engine._annexBFunctionDeclarations.Should().BeNull("no code runs any more");
    }

    [Test]
    public void AHostExceptionThatEndsBothScriptsLeavesNoDecisionBehind()
    {
        var engine = new Engine();
        var exception = new InvalidOperationException("the host's own");
        engine.SetValue("run", new Action(() => engine.Execute("{ function inner() {} } stop(); { function never() {} }")));
        engine.SetValue("stop", new Action(() => throw exception));

        Caught.Exception(() => engine.Execute("run(); { function outer() {} }")).Should().BeSameAs(exception);

        engine._annexBFunctionDeclarations.Should().BeNull();
        engine.Evaluate("{ function next() {} } [typeof inner, typeof never, typeof outer, typeof next].join()").AsString()
            .Should().Be("function,undefined,undefined,function");
    }

    private static string EvaluateBothWays(string script)
    {
        var fromSource = new Engine().Evaluate(script).AsString();
        new Engine().Evaluate(Engine.PrepareScript(script)).AsString().Should().Be(fromSource);
        return fromSource;
    }
}
