#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>AsyncDisposableStack.prototype.adopt</c>
/// (https://tc39.es/ecma262/#sec-asyncdisposablestack.prototype.adopt) adds a resource with the hint async-dispose, whose
/// closure returns what the callback returned, so <c>disposeAsync</c> awaits it as it awaits a deferred callback. It used
/// to drop the promise: the next resource was closed too early, and a rejection was lost (sebastienros/jint#5187). All
/// expected values are Node 26's.
/// </summary>
public class AsyncDisposableStackAdoptTests
{
    private const string Prelude = """
        const log = [];
        // Logs when it starts and when it ends, several microtasks later, so whatever does not wait for it logs in between.
        async function slow(entry) { log.push(entry); for (let i = 0; i < 10; i++) await null; log.push(entry + ' done'); }
        function show(v) {
          return v instanceof SuppressedError ? 'SuppressedError(' + show(v.error) + ' over ' + show(v.suppressed) + ')' : String(v);
        }
        async function outcome(stack) {
          try { await stack.disposeAsync(); return 'disposed'; } catch (e) { return show(e); }
        }

        """;

    private static string Run(string body)
        => new Engine().Evaluate(Prelude + "(async () => {" + body + "})()").UnwrapIfPromise().AsString();

    [Fact]
    public void AResourceIsClosedAfterThePromiseOfTheOneBeforeItSettled()
    {
        Run("""
            async function save() {
              await using stack = new AsyncDisposableStack();
              stack.adopt('connection', async name => { log.push('close ' + name); });
              stack.adopt('transaction', async name => {
                log.push('commit ' + name);
                await null;
                log.push('committed ' + name);
                throw new Error('disk full');
              });
            }
            try { await save(); log.push('saved'); } catch (e) { log.push('caught: ' + e.message); }
            return log.join(', ');
            """).Should().Be("commit transaction, committed transaction, close connection, caught: disk full");
    }

    [Theory]
    [InlineData("() => Promise.reject('no')", "no")]
    [InlineData("() => { throw 'no'; }", "no")]
    [InlineData("() => ({ then(resolve, reject) { reject('no'); } })", "no")]
    [InlineData("() => Promise.resolve('ignored')", "disposed")]
    [InlineData("() => 1", "disposed")]
    public void DisposeAsyncSettlesWithTheOutcomeOfTheCallback(string callback, string expected)
    {
        Run($"const stack = new AsyncDisposableStack(); stack.adopt(1, {callback}); return outcome(stack);").Should().Be(expected);
    }

    [Fact]
    public void TwoRejectionsAreAggregated()
    {
        Run("""
            const stack = new AsyncDisposableStack();
            stack.adopt(1, () => Promise.reject('first'));
            stack.adopt(2, () => Promise.reject('second'));
            return outcome(stack);
            """).Should().Be("SuppressedError(first over second)");
    }

    [Fact]
    public void AnAdoptedResourceIsAwaitedInItsPlaceAmongTheOthers()
    {
        Run("""
            const stack = new AsyncDisposableStack();
            stack.defer(() => slow('defer'));
            stack.adopt('a', value => slow('adopt ' + value));
            stack.use({ [Symbol.asyncDispose]() { return slow('use'); } });
            stack.adopt('b', value => slow('adopt ' + value));
            await stack.disposeAsync();
            log.push('disposed');
            return log.join(', ');
            """).Should().Be("adopt b, adopt b done, use, use done, adopt a, adopt a done, defer, defer done, disposed");
    }

    [Fact]
    public void AMovedResourceIsAwaitedByTheNewStack()
    {
        Run("""
            const stack = new AsyncDisposableStack();
            stack.adopt('a', value => slow('adopt ' + value));
            const moved = stack.move();
            await stack.disposeAsync();
            log.push('old disposed');
            await moved.disposeAsync();
            log.push('new disposed');
            return log.join(', ');
            """).Should().Be("old disposed, adopt a, adopt a done, new disposed");
    }

    [Fact]
    public void TheCallbackGetsTheValueAloneAndNoReceiver()
    {
        Run("""
            const stack = new AsyncDisposableStack();
            const value = {};
            let seen;
            const returned = stack.adopt(value, function () { 'use strict'; seen = [this === undefined, arguments.length, arguments[0] === value]; });
            await stack.disposeAsync();
            return JSON.stringify([returned === value, ...seen]);
            """).Should().Be("[true,true,1,true]");
    }

    [Fact]
    public void ASyncStackIgnoresWhatTheCallbackReturns()
    {
        Run("""
            const stack = new DisposableStack();
            stack.adopt('a', value => { log.push('called'); return { get then() { log.push('then read'); } }; });
            log.push(String(stack.dispose()));
            return log.join(', ');
            """).Should().Be("called, undefined");
    }
}
