#nullable enable

using Jint.Native.Function;
using Jint.Runtime;
using Jint.Runtime.Environments;
using Jint.Runtime.Interpreter;

namespace Jint.Tests.Runtime;

/// <summary>
/// Where the slot array of a call goes when the call returns, and what the next call finds in it. A function instance's
/// first return hands the array to <c>State._cachedSlots</c>, which every instance and engine running that function
/// shares, so closures that are called once pass one array on. From its second call on, the instance keeps the array on
/// the environment parked in <c>_envReuse</c>. Either way the array is parked once, and empty.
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
    /// What holds whichever of the two places a return chose: no parked array holds anything of an earlier call, and
    /// none is parked twice, where two calls would write to it.
    /// </summary>
    private static void ShouldBeParkedEmpty(ScriptFunction function)
    {
        var attached = ParkedEnvironmentOf(function)._slots;
        var shared = StateOf(function)._cachedSlots;
        if (attached is not null)
        {
            ShouldBeEmpty(attached);
            attached.Should().NotBeSameAs(shared);
        }

        if (shared is not null || attached is null)
        {
            ShouldBeEmpty(shared);
        }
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
    public void AFunctionConstructorFunctionParksItsArrayOnTheSharedState()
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
        state._dynamicCachedEnv!._slots.Should().BeNull();
        ShouldBeEmpty(state._cachedSlots);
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
    public void TheFirstReturnFeedsTheSharedCacheAndLaterOnesKeepTheArray()
    {
        var engine = new Engine();
        engine.Execute(Probe);
        var probe = FunctionOf(engine, "probe");
        var state = StateOf(probe);

        engine.Execute("probe(1, 2)");
        ParkedEnvironmentOf(probe)._slots.Should().BeNull("the first return hands the array to the shared cache");
        var array = state._cachedSlots;
        ShouldBeEmpty(array);

        engine.Execute("probe(1, 2)");
        var environment = ParkedEnvironmentOf(probe);
        environment._slots.Should().BeSameAs(array, "the second call takes the array and keeps it");
        state._cachedSlots.Should().BeNull("an array is parked in one place only");
        ShouldBeEmpty(environment._slots);

        // What another instance parks is not touched any more.
        var sentinel = new Binding[state.SlotNames!.Length];
        state._cachedSlots = sentinel;
        for (var i = 0; i < 3; i++)
        {
            engine.Execute("probe(1, 2)");
            ParkedEnvironmentOf(probe).Should().BeSameAs(environment);
            environment._slots.Should().BeSameAs(array);
            state._cachedSlots.Should().BeSameAs(sentinel);
            ShouldBeEmpty(array);
        }
    }

    [Test]
    public void ClosuresCalledOncePassOneArrayOn()
    {
        var engine = new Engine();
        engine.Execute("""
            function make() { return function (x) { return x + 1; }; }
            var sample = make();
            """);
        var state = StateOf(FunctionOf(engine, "sample"));

        engine.Execute("make()(1);");
        var array = state._cachedSlots;
        array.Should().NotBeNull();

        for (var i = 0; i < 5; i++)
        {
            engine.Evaluate("make()(1)").Should().Be(2);
            state._cachedSlots.Should().BeSameAs(array, "a closure called once allocates no slot array");
        }
    }

    [Test]
    public void EnginesSharingAPreparedScriptKeepDifferentArrays()
    {
        var prepared = Engine.PrepareScript("function f(a) { return a; } f(1); f(2); f(3);");
        var first = new Engine();
        var second = new Engine();
        first.Execute(prepared);
        second.Execute(prepared);

        var firstFunction = FunctionOf(first, "f");
        var secondFunction = FunctionOf(second, "f");
        StateOf(firstFunction).Should().BeSameAs(StateOf(secondFunction));

        var firstArray = ParkedEnvironmentOf(firstFunction)._slots;
        var secondArray = ParkedEnvironmentOf(secondFunction)._slots;
        ShouldBeEmpty(firstArray);
        ShouldBeEmpty(secondArray);
        firstArray.Should().NotBeSameAs(secondArray);
        StateOf(firstFunction)._cachedSlots.Should().BeNull("each engine keeps the array its function took");
    }
}
