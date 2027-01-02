#nullable enable

using Jint.Native.Function;
using Jint.Runtime;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime;

/// <summary>
/// Where the slot array of a call goes when the call returns, and what the next call finds in it. Every return parks the
/// array on <c>JintFunctionDefinition.ParkedSlots</c>, which the instances of one definition share, so closures that are
/// created again and again pass one array on. The definition belongs to one engine. The array is parked empty.
/// </summary>
public class CallSlotReuseTests
{
    /// <summary>
    /// Reports what the call found in its bindings before it wrote to any of them, then fills them all.
    /// </summary>
    private const string Probe = """
        function probe(a, b) {
            var found = String(a) + ',' + String(b) + ',' + String(v);
            try { l; found += ',l'; } catch (e) { found += ',' + e.name; }
            try { c; found += ',c'; } catch (e) { found += ',' + e.name; }
            a = 'old-a'; b = 'old-b';
            var v = 'old-v';
            let l = 'old-l';
            const c = 'old-c';
            return found;
        }
        """;

    private const string FreshBindings = "undefined,undefined,undefined,ReferenceError,ReferenceError";

    private static ScriptFunction FunctionOf(Engine engine, string name) => (ScriptFunction) engine.GetValue(name);

    private static JintFunctionDefinition.State StateOf(ScriptFunction function) => function._functionDefinition!.Initialize();

    private static FunctionEnvironment ParkedEnvironmentOf(ScriptFunction function)
        => function._envReuse.Should().BeOfType<FunctionEnvironment>().Which;

    private static void ShouldBeEmpty(Binding[]? slots)
    {
        slots.Should().NotBeNull();
        foreach (var slot in slots!)
        {
            slot.IsInitialized().Should().BeFalse("a parked array holds nothing of the call it served");
        }
    }

    /// <summary>
    /// The array is parked on the definition and holds nothing of an earlier call, nor does the one that the parked
    /// environment refers to, which may be another.
    /// </summary>
    private static void ShouldBeParkedEmpty(ScriptFunction function)
    {
        ShouldBeEmpty(ParkedEnvironmentOf(function)._slots);
        ShouldBeEmpty(function._functionDefinition!.ParkedSlots);
    }

    [Test]
    public void EveryCallStartsWithFreshBindings()
    {
        var engine = new Engine();
        engine.Execute(Probe);

        for (var i = 0; i < 5; i++)
        {
            engine.Evaluate("probe()").Should().Be(FreshBindings, $"call {i + 1} must not see an earlier one");
        }

        engine.Evaluate("probe(1)").Should().Be("1,undefined,undefined,ReferenceError,ReferenceError");
        engine.Evaluate("probe()").Should().Be(FreshBindings);
    }

    [Test]
    public void ACallFromAWarmSiteStartsWithFreshBindings()
    {
        var engine = new Engine();
        engine.Execute(Probe);

        engine.Evaluate($$"""
            var wrong = 0;
            for (var i = 0; i < 50; i++) { if (probe() !== '{{FreshBindings}}') wrong++; }
            wrong;
            """).Should().Be(0);
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    public void ACallAfterOneThatThrewStartsWithFreshBindings(int throwingCall)
    {
        var engine = new Engine();
        engine.Execute("""
            function f(shouldThrow, a) {
                var found = String(a) + ',' + String(v);
                try { l; found += ',l'; } catch (e) { found += ',' + e.name; }
                a = 'old-a';
                var v = 'old-v';
                let l = 'old-l';
                if (shouldThrow) throw new Error(found);
                return found;
            }
            """);

        for (var call = 1; call <= 5; call++)
        {
            var found = call == throwingCall
                ? Invoking(() => engine.Evaluate("f(true)")).Should().ThrowExactly<JavaScriptException>().Which.Message
                : engine.Evaluate("f(false)").AsString();
            found.Should().Be("undefined,undefined,ReferenceError", $"call {call} must not see an earlier one");
        }

        ShouldBeParkedEmpty(FunctionOf(engine, "f"));
    }

    [Test]
    public void AFunctionCalledAgainThroughACallbackKeepsTheBindingsOfEachActivation()
    {
        var engine = new Engine();
        engine.Execute("""
            function invoke(callback, value) { return callback(value); }
            function visit(depth) {
                var before = 'v' + depth;
                let inner = depth > 0 ? invoke(visit, depth - 1) : '';
                const after = depth;
                return before + '/' + after + (inner === '' ? '' : ' ' + inner);
            }
            """);

        // Not a direct call by name, so the function keeps one environment rather than a pool of them. An inner
        // activation parks its own before the outer one returns.
        StateOf(FunctionOf(engine, "visit")).IsDirectRecursive.Should().BeFalse();
        for (var i = 0; i < 4; i++)
        {
            engine.Evaluate("visit(3)").Should().Be("v3/3 v2/2 v1/1 v0/0");
            engine.Evaluate("visit(0)").Should().Be("v0/0");
        }

        ShouldBeParkedEmpty(FunctionOf(engine, "visit"));
    }

    [Test]
    public void ABuiltInCallbackThatReentersKeepsTheBindingsOfEachActivation()
    {
        var engine = new Engine();
        engine.Execute("""
            var total = function (items) {
                var sum = 0;
                let seen = '';
                items.forEach(add);
                return seen + sum;
            };
            var add = function (x) { if (Array.isArray(x)) { log.push(total(x)); } else { log.push(x); } };
            var log = [];
            """);

        for (var i = 0; i < 4; i++)
        {
            engine.Evaluate("log = []; total([1, [2, [3]], 4]); log.join()").Should().Be("1,2,3,0,0,4");
        }
    }

    [Test]
    public void EnginesSharingAPreparedScriptKeepTheirBindingsApart()
    {
        var prepared = Engine.PrepareScript(Probe + "\nprobe(id);");
        var engines = new[] { new Engine(), new Engine(), new Engine() };
        for (var i = 0; i < engines.Length; i++)
        {
            engines[i].SetValue("id", "engine" + i);
        }

        for (var round = 0; round < 4; round++)
        {
            for (var i = 0; i < engines.Length; i++)
            {
                engines[i].Evaluate(prepared).Should().Be($"engine{i},undefined,undefined,ReferenceError,ReferenceError");
                engines[i].Evaluate("probe()").Should().Be(FreshBindings);
            }
        }
    }

    [Test]
    public void EnginesOnSeveralThreadsShareNoSlotArray()
    {
        const int engineCount = 8;
        var prepared = Engine.PrepareScript("""
            function mix(a, b) { var v = a * 3; let l = b + v; const c = l - a; return a + b + v + l + c; }
            var wrong = 0;
            for (var i = 0; i < 20000; i++) {
                if (mix(id, i) !== 3 * i + 9 * id) wrong++;
                if ((function (x) { var y = x + id; return y; })(i) !== i + id) wrong++;
            }
            wrong;
            """);

        var wrong = new double[engineCount];
        Parallel.For(0, engineCount, i =>
        {
            var engine = new Engine();
            engine.SetValue("id", i + 1);
            wrong[i] = engine.Evaluate(prepared).AsNumber();
        });

        wrong.Should().OnlyContain(count => count == 0);
    }

    [Test]
    public void ConstructingBetweenCallsLeavesTheInstanceAlone()
    {
        var engine = new Engine();
        engine.Execute("""
            var made = [];
            function F(a) {
                var found = String(v);
                var v = a;
                let l = 'l' + a;
                if (new.target) { this.value = l; this.found = found; }
                return found;
            }
            """);

        for (var i = 0; i < 4; i++)
        {
            engine.Evaluate("F(1)").Should().Be("undefined");
            engine.Evaluate("var o = new F(2); o.value + ',' + o.found").Should().Be("l2,undefined");
        }
    }

    [Test]
    public void TailCallsHandOnTheirArgumentsBeforeTheSlotsAreCleared()
    {
        var engine = new Engine();
        engine.Execute("""
            'use strict';
            function even(n, tag) { let next = n - 1; const t = tag + 'e'; return n === 0 ? t : odd(next, t); }
            function odd(n, tag) { let next = n - 1; const t = tag + 'o'; return n === 0 ? t : even(next, t); }
            """);

        for (var i = 0; i < 4; i++)
        {
            engine.Evaluate("even(5, '')").Should().Be("eoeoeo");
            engine.Evaluate("odd(2, '>')").Should().Be(">oeo");
        }

        ShouldBeParkedEmpty(FunctionOf(engine, "even"));
        ShouldBeParkedEmpty(FunctionOf(engine, "odd"));
    }

    [Test]
    public void SuspendedActivationsKeepTheirOwnBindings()
    {
        var engine = new Engine();
        engine.Execute("""
            function* gen(a) { let l = a; yield l; l = l + '!'; yield l; }
            async function later(a) { let l = a; await null; log.push(l); }
            var log = [];
            """);

        engine.Evaluate("""
            var first = gen('x'), second = gen('y');
            [first.next().value, second.next().value, first.next().value, second.next().value].join();
            """).Should().Be("x,y,x!,y!");
        engine.Execute("later(1); later(2); later(3);");
        engine.Evaluate("log.join()").Should().Be("1,2,3");

        FunctionOf(engine, "gen")._envReuse.Should().BeNull("a suspended activation still needs its environment");
        FunctionOf(engine, "later")._envReuse.Should().BeNull("a suspended activation still needs its environment");
    }

    /// <summary>
    /// An activation with an arguments object that a host exception ends does not give its environment back, because
    /// the object may still read from it. The function, or the pool of a recursive one, lets go of it all the same.
    /// </summary>
    [TestCase("function use(o) { var n = arguments.length; stop(); }", "use({})", false)]
    [TestCase("function use(o) { var n = arguments.length; stop(); }", "new use({})", false)]
    [TestCase("function use(o, again) { var n = arguments.length; if (again) { use({}, false); } stop(); }", "use({}, true)", true)]
    public void AnInterruptedActivationWithAnArgumentsObjectLeavesNoEnvironmentBehind(string function, string call, bool recursive)
    {
        var engine = new Engine();
        engine.Execute(function);
        var use = FunctionOf(engine, "use");
        StateOf(use).IsDirectRecursive.Should().Be(recursive);

        // The activation that is interrupted has to take an environment that an earlier one left.
        engine.SetValue("stop", new Action(() => { }));
        engine.Execute($"{call}; {call};");

        FunctionEnvironment? interrupted = null;
        engine.SetValue("stop", new Action(() =>
        {
            interrupted = (FunctionEnvironment) engine.ExecutionContext.LexicalEnvironment;
            throw new InvalidOperationException("host");
        }));
        Invoking(() => engine.Execute(call)).Should().Throw<InvalidOperationException>();

        interrupted.Should().NotBeNull();
        if (recursive)
        {
            use._envReuse.Should().BeOfType<RecursiveEnvPool>().Which.Refers(interrupted!).Should().BeFalse();
        }
        else
        {
            use._envReuse.Should().BeNull();
        }

        engine.SetValue("stop", new Action(() => { }));
        engine.Execute($"{call}; {call};");
    }

    [Test]
    public void AFunctionWhoseParkedEnvironmentWasDiscardedStartsOver()
    {
        var engine = new Engine();
        engine.Execute(Probe);
        engine.Execute("probe(); probe(); probe();");

        engine.Advanced.DiscardInterpreterCaches();
        FunctionOf(engine, "probe")._envReuse.Should().BeNull();

        for (var i = 0; i < 3; i++)
        {
            engine.Evaluate("probe()").Should().Be(FreshBindings);
        }

        ShouldBeParkedEmpty(FunctionOf(engine, "probe"));
    }

    [Test]
    public void AFunctionConstructorFunctionParksItsArrayOnItsDefinition()
    {
        var engine = new Engine();
        engine.Execute("""
            var body = "var found = String(a) + ',' + String(v); a = 'old-a'; var v = 'old-v'; return found;";
            var f = new Function('a', body);
            var g = new Function('a', body);
            """);

        for (var i = 0; i < 4; i++)
        {
            engine.Evaluate("f() + ';' + g()").Should().Be("undefined,undefined;undefined,undefined");
        }

        var function = FunctionOf(engine, "f");
        var state = StateOf(function);
        function._envReuse.Should().BeNull("the environment is parked on the definition");
        state._dynamicCachedEnv.Should().NotBeNull();
        ShouldBeEmpty(state._dynamicCachedEnv!._slots);
        ShouldBeEmpty(function._functionDefinition!.ParkedSlots);
    }

    [Test]
    public void AClosureResolvesThroughTheParkedEnvironmentOfTheCallThatMadeIt()
    {
        var engine = new Engine();
        engine.Execute("""
            var answer = 42;
            var a = 'global a';
            function make(p, q) { var r = p + q; return function () { return answer; }; }
            var first = make(1, 2), second = make(3, 4), third = make(5, 6);
            """);

        StateOf(FunctionOf(engine, "make")).EnvironmentMayEscape.Should().BeFalse();
        engine.Evaluate("first() + second() + third()").Should().Be(126);
        engine.Execute("answer = 1; make(7, 8);");
        engine.Evaluate("first() + second() + third()").Should().Be(3);
    }

    [Test]
    public void EveryReturnParksTheSameArrayOnTheDefinition()
    {
        var engine = new Engine();
        engine.Execute(Probe);
        var probe = FunctionOf(engine, "probe");
        var definition = probe._functionDefinition!;

        definition.ParkedSlots.Should().BeNull();
        engine.Execute("probe(1, 2)");
        var array = definition.ParkedSlots;
        ShouldBeEmpty(array);

        for (var i = 0; i < 3; i++)
        {
            engine.Execute("probe(1, 2)");
            definition.ParkedSlots.Should().BeSameAs(array);
            ShouldBeEmpty(array);
        }
    }

    [InterpreterOnly("compiled code has no environment whose slots could be used again")]
    [TestCase(1)]
    [TestCase(3)]
    public void ClosuresCreatedAgainPassOneArrayOn(int callsPerClosure)
    {
        var engine = new Engine();
        engine.Execute("""
            function make() { return function (x) { return x + 1; }; }
            function run(calls) { var f = make(), r = 0; for (var i = 0; i < calls; i++) { r = f(r); } return r; }
            var sample = make();
            """);
        var definition = FunctionOf(engine, "sample")._functionDefinition!;

        engine.Evaluate($"run({callsPerClosure})").Should().Be(callsPerClosure);
        var array = definition.ParkedSlots;
        array.Should().NotBeNull();

        for (var i = 0; i < 5; i++)
        {
            engine.Evaluate($"run({callsPerClosure})").Should().Be(callsPerClosure);
            definition.ParkedSlots.Should().BeSameAs(array, "a closure of a known definition allocates no slot array");
        }
    }

    [Test]
    public void AnActivationThatStartsMeanwhileAllocatesAndTheLastReturnStays()
    {
        var engine = new Engine();
        engine.Execute("""
            function invoke(callback, value) { return callback(value); }
            function visit(depth) { return depth > 0 ? invoke(visit, depth - 1) : park(); }
            """);
        var definition = FunctionOf(engine, "visit")._functionDefinition!;

        engine.SetValue("park", new Action(() => { }));
        engine.Execute("visit(0)");
        var outermost = definition.ParkedSlots;

        var whileRunning = new List<bool>();
        engine.SetValue("park", new Action(() => whileRunning.Add(definition.ParkedSlots is null)));
        engine.Execute("visit(2)");

        whileRunning.Should().Equal(true);
        definition.ParkedSlots.Should().BeSameAs(outermost, "the outermost activation took it first and returned last");
        ShouldBeEmpty(outermost);
    }

    [Test]
    public void AFunctionWhoseEnvironmentMayEscapeParksNothing()
    {
        var engine = new Engine();
        engine.Execute("function make(a) { return function () { return a; }; } var one = make(1), two = make(2), three = make(3);");

        var make = FunctionOf(engine, "make");
        StateOf(make).EnvironmentMayEscape.Should().BeTrue();
        make._functionDefinition!.ParkedSlots.Should().BeNull();
        engine.Evaluate("[one(), two(), three()].join()").Should().Be("1,2,3");
    }

    [InterpreterOnly("compiled code has no environment whose slots could be used again")]
    [Test]
    public void EnginesSharingAPreparedScriptKeepDifferentArrays()
    {
        // The state of a function is on the syntax tree, which both engines run. The definition is not.
        var prepared = Engine.PrepareScript("function f(a) { return a; } f(1); f(2); f(3);");
        var first = new Engine();
        var second = new Engine();
        for (var run = 0; run < 3; run++)
        {
            first.Execute(prepared);
            second.Execute(prepared);

            var firstDefinition = FunctionOf(first, "f")._functionDefinition!;
            var secondDefinition = FunctionOf(second, "f")._functionDefinition!;
            firstDefinition.Initialize().Should().BeSameAs(secondDefinition.Initialize());
            firstDefinition.Should().NotBeSameAs(secondDefinition);
            ShouldBeEmpty(firstDefinition.ParkedSlots);
            ShouldBeEmpty(secondDefinition.ParkedSlots);
            firstDefinition.ParkedSlots.Should().NotBeSameAs(secondDefinition.ParkedSlots);
        }
    }
}
