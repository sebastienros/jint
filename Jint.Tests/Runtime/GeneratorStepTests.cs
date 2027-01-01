#nullable enable

using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// A consumer that takes only the values of a generator resumes it without a call of <c>next</c> and without a result
/// object. Nothing that a script can see may tell.
/// </summary>
public class GeneratorStepTests
{
    /// <summary>
    /// A result object for each step took 96 bytes.
    /// </summary>
    [TestCase("(function (n) { for (const x of g(n)) { } })")]
    [TestCase("(function (n) { const [...rest] = { [Symbol.iterator]() { return g(n).drop(n); } }; })")]
    public void AStepMakesNoResultObject(string source)
    {
        var engine = new Engine();
        engine.Execute("function* g(n) { for (let i = 0; i < n; i++) { yield true; } }");
        var run = engine.Evaluate(source);

        long Allocated(int steps)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.Call(run, JsValue.Undefined, [steps]);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }

        Allocated(1_000);
        Allocated(1_000);
        ((Allocated(21_000) - Allocated(1_000)) / 20_000d).Should().BeLessThan(48);
    }

    private const string Consumers = """
        const log = [];
        const consumers = {
            forOf(it) { const out = []; for (const x of it) { out.push(x); } return out; },
            spread(it) { return [...it]; },
            call(it) { return (function () { return [...arguments]; })(...it); },
            from(it) { return Array.from(it); },
            pattern(it) { const [...all] = it; return all; },
            helper(it) { return it.map(x => x).toArray(); },
            set(it) { return [...new Set(it)]; },
        };
        function* g() { log.push('start'); const r = yield 1; log.push(String(r)); yield 2; log.push('end'); return 3; }
        """;

    private static readonly string[] ConsumerNames = ["forOf", "spread", "call", "from", "pattern", "helper", "set"];

    [Test]
    public void TheValuesArriveAndTheReturnValueDoesNot([ValueSource(nameof(ConsumerNames))] string consumer)
    {
        var engine = new Engine();
        engine.Execute(Consumers);
        engine.Evaluate($"const it = g(); [consumers.{consumer}(it), consumers.{consumer}(it), JSON.stringify(it.next()), log].join('|')")
            .AsString().Should().Be("1,2||{\"done\":true}|start,undefined,end");
    }

    [Test]
    public void AReplacedNextDrivesTheIteration(
        [ValueSource(nameof(ConsumerNames))] string consumer,
        [Values("it", "g.prototype", "Object.getPrototypeOf(g.prototype)")] string holder)
    {
        var engine = new Engine();
        engine.Execute(Consumers);
        engine.Evaluate($$"""
            const it = g(), original = it.next;
            {{holder}}.next = function () { log.push('next'); return original.call(this); };
            [consumers.{{consumer}}(it), log].join('|')
            """).AsString().Should().Be("1,2|next,start,next,undefined,next,end");
    }

    [Test]
    public void ANextThatIsReplacedDuringTheLoopIsNotCalled()
    {
        new Engine().Evaluate("""
            function* g() { yield 1; yield 2; }
            const out = [], it = g();
            for (const x of it) { out.push(x); it.next = Object.getPrototypeOf(g.prototype).next = () => { throw 'called'; }; }
            out.join()
            """).AsString().Should().Be("1,2");
    }

    [Test]
    public void AGeneratorWithoutANextIsRefused()
    {
        new Engine().Evaluate("""
            function* g() { yield 1; }
            const it = Object.setPrototypeOf(g(), { [Symbol.iterator]() { return this; } });
            let error;
            try { for (const x of it) { } } catch (e) { error = e; }
            error.constructor.name
            """).AsString().Should().Be("TypeError");
    }

    [TestCase("for (const x of it) { break; }", "got return,finally")]
    [TestCase("const [x] = it;", "got return,finally")]
    [TestCase("const [x, y, z] = it;", "finally")]
    [TestCase("try { for (const x of it) { throw 'body'; } } catch (e) { log.push(e); }", "got return,finally,body")]
    public void ReturnIsReadAndCalledOnAnEarlyExit(string consumer, string expected)
    {
        new Engine().Evaluate($$"""
            const log = [];
            function* g() { try { yield 1; yield 2; } finally { log.push('finally'); } }
            const original = Object.getPrototypeOf(g.prototype).return;
            Object.defineProperty(g.prototype, 'return', { get() { log.push('got return'); return original; } });
            const it = g();
            {{consumer}}
            log.push(it.next().done);
            log.join()
            """).AsString().Should().Be(expected + ",true");
    }

    [Test]
    public void AGeneratorThatRunsCannotBeResumed([ValueSource(nameof(ConsumerNames))] string consumer)
    {
        var engine = new Engine();
        engine.Execute(Consumers);
        engine.Evaluate($$"""
            function* self() { try { consumers.{{consumer}}(it); } catch (e) { yield e.constructor === TypeError; } yield 'on'; }
            const it = self();
            consumers.{{consumer}}(it).join()
            """).AsString().Should().Be("true,on");
    }

    [Test]
    public void AnErrorCompletesTheGeneratorAndClosesNothing([ValueSource(nameof(ConsumerNames))] string consumer)
    {
        var engine = new Engine();
        engine.Execute(Consumers);
        engine.Evaluate($$"""
            function* bad() { yield 1; throw 'bad'; }
            const it = bad();
            it.return = () => { log.push('closed'); return {}; };
            try { consumers.{{consumer}}(it); } catch (e) { log.push(e); }
            log.push(consumers.{{consumer}}(it).length);
            log.join()
            """).AsString().Should().Be("bad,0");
    }

    /// <summary>
    /// A <c>yield*</c> hands the result object of its iterator on, and the consumer reads it. An elision of a pattern is
    /// IteratorStep and does not read the value.
    /// </summary>
    [TestCase("for (const x of outer()) { log.push(x); }", "done,done,value,1,done,done,value,2,done,value")]
    [TestCase("const [x, ,] = outer(); log.push(x);", "done,done,value,done,done,1")]
    public void TheResultOfADelegateIsReadOnceByTheConsumer(string consumer, string expected)
    {
        new Engine().Evaluate($$"""
            const log = [];
            const inner = { [Symbol.iterator]() { let i = 0; return { next() {
                const n = ++i;
                return { get done() { log.push('done'); return n > 2; }, get value() { log.push('value'); return n; } };
            } }; } };
            function* outer() { yield* inner; }
            {{consumer}}
            log.join()
            """).AsString().Should().Be(expected);
    }

    [Test]
    public void AGeneratorOfAnotherRealmIsSteppedInItsRealm()
    {
        var engine = new Engine();
        engine.SetValue("other", engine._host.CreateRealm().GlobalObject);
        engine.Evaluate("""
            const g = other.Function('return function* () { yield [].constructor; try { null.x; } catch (e) { yield e.constructor; } }')();
            const seen = [];
            for (const x of g()) { seen.push(x); }
            Object.getPrototypeOf(g.prototype).next = Object.getPrototypeOf((function* () { }).prototype).next;
            const swapped = [...g()];
            [seen[0] === other.Array, seen[1] === other.TypeError, swapped[0] === other.Array, swapped.length].join()
            """).AsString().Should().Be("true,true,true,2");
    }

    [Test]
    public void AStatementLimitStopsAnEndlessGenerator(
        [Values("for (const x of g()) { }", "[...g()]", "const [...all] = g();", "for (const x of g());")] string consumer)
    {
        var engine = new Engine(options => options.LimitStatements(1_000));
        engine.Execute("function* g() { while (true) { yield 1; } }");

        Invoking(() => engine.Execute($"{{ {consumer} }}")).Should().ThrowExactly<StatementsCountOverflowException>();
        engine.Evaluate("1 + 1").Should().Be(2);
    }
}
