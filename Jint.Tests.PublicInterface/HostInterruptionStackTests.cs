#nullable enable

using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Jint.Runtime;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// An exception that script cannot catch, on its way out of a recursion that settles a promise at every level. Each level
/// lets the exception go on. Done from inside its <c>catch</c>, that keeps every frame below on the stack, and the exception
/// ends the process at a depth the script itself is far away from. Done by throwing it again after the handler, it copies the
/// stack trace, and one exception takes a gigabyte at 1,000 levels.
/// </summary>
/// <remarks>
/// A stack overflow cannot fail a test, it ends the test run. So the threads here have far more stack than even that needs,
/// and the tests compare how much of it is used.
/// </remarks>
[NonParallelizable]
public class HostInterruptionStackTests
{
    /// <summary>
    /// Fewer levels ended the process on a stack of 1 MB: 130 for the <c>then</c> getter, 140 for the async generator.
    /// </summary>
    private const int Depth = 200;

    /// <summary>
    /// A script with a function <c>descend(n)</c>, which calls itself through the engine and runs <c>stop()</c> when
    /// <c>n</c> is 0.
    /// </summary>
    public sealed record Shape(string Name, string Script, string Run = "descend(depth);")
    {
        public override string ToString() => Name;
    }

    private static readonly Shape[] _shapes =
    [
        new("then getter", """
            function descend(n) {
                if (n === 0) return stop();
                new Promise(resolve => { resolve({ get then() { descend(n - 1); } }); });
            }
            """),
        new("next of an async generator", """
            function descend(n) {
                if (n === 0) return stop();
                (async function* () { descend(n - 1); })().next();
            }
            """),
        new("next of an async generator that delegates", """
            function descend(n) {
                if (n === 0) return stop();
                const inner = { [Symbol.asyncIterator]() { return this; }, next() { descend(n - 1); return { done: true }; } };
                (async function* () { yield* inner; })().next();
            }
            """),
        new("next of an async generator that has ended", """
            var left = 0;
            var ended = (async function* () { })();
            ended.return();
            Object.defineProperty(Object.prototype, 'then', {
                get() {
                    const n = left;
                    left = 0;
                    if (n > 0 && this.done) descend(n - 1);
                },
            });
            function descend(n) {
                if (n === 0) return stop();
                left = n;
                ended.next();
            }
            """),
        new("return of an async generator that has not started", """
            function descend(n) {
                if (n === 0) return stop();
                (async function* () { })().return(descendsWhenAwaited(n));
            }
            """),
        new("return of an async generator at a yield", """
            var waiting = [];
            for (let i = 0; i <= depth; i++) {
                waiting[i] = (async function* () { yield 1; })();
                waiting[i].next();
            }
            function descend(n) {
                if (n === 0) return stop();
                waiting[n].return(descendsWhenAwaited(n));
            }
            """),
        new("throw of an async generator that delegates", """
            var waiting = [];
            for (let i = 0; i <= depth; i++) {
                const inner = {
                    [Symbol.asyncIterator]() { return this; },
                    next() { return { value: 1, done: false }; },
                    throw() { descend(i - 1); return { done: true }; },
                };
                waiting[i] = (async function* () { yield* inner; })();
                waiting[i].next();
            }
            function descend(n) {
                if (n === 0) return stop();
                waiting[n].throw(1);
            }
            """),
        new("throw of an async generator whose delegate has no throw", """
            var waiting = [];
            for (let i = 0; i <= depth; i++) {
                const inner = {
                    [Symbol.asyncIterator]() { return this; },
                    next() { return { value: 1, done: false }; },
                    return() { descend(i - 1); return { }; },
                };
                waiting[i] = (async function* () { yield* inner; })();
                waiting[i].next();
            }
            function descend(n) {
                if (n === 0) return stop();
                waiting[n].throw(1);
            }
            """),
        new("disposal of an async function", """
            async function disposes(n) { await using r = { [Symbol.asyncDispose]() { descend(n - 1); } }; }
            function descend(n) { if (n === 0) return stop(); disposes(n); }
            """),
        new("disposal of an async function after a throw", """
            async function disposes(n) { await using r = { [Symbol.asyncDispose]() { descend(n - 1); } }; throw 1; }
            function descend(n) { if (n === 0) return stop(); disposes(n); }
            """),
        new("disposal of an async generator", """
            async function* disposes(n) { await using r = { [Symbol.asyncDispose]() { descend(n - 1); } }; }
            function descend(n) { if (n === 0) return stop(); disposes(n).next(); }
            """),
#if NET8_0_OR_GREATER
        new("job of a handler in a checkpoint", """
            var left = depth;
            var target = new EventTarget();
            var dispatch = target.dispatchEvent.bind(target);
            var descend = () => { Promise.resolve(new Event('x')).then(dispatch); };
            target.addEventListener('x', () => { if (left-- > 0) descend(); else stop(); });
            """),
        new("job of a thenable in a checkpoint", """
            var left = depth;
            var target = new EventTarget();
            var descend = () => { Promise.resolve({ then: target.dispatchEvent.bind(target, new Event('x')) }); };
            target.addEventListener('x', () => { if (left-- > 0) descend(); else stop(); });
            """),
        new("job of a disposal in a checkpoint", """
            var left = depth;
            var target = new EventTarget();
            var descend = async () => {
                await using second = { [Symbol.asyncDispose]: target.dispatchEvent.bind(target, new Event('x')) };
                await using first = { [Symbol.asyncDispose]() { } };
            };
            target.addEventListener('x', () => { if (left-- > 0) descend(); else stop(); });
            """),
        new("job of a delegation in a checkpoint", """
            var left = depth;
            var target = new EventTarget();
            var descend = () => {
                const result = Object.defineProperty({ }, 'done', { get: target.dispatchEvent.bind(target, new Event('x')) });
                const inner = { [Symbol.asyncIterator]() { return this; }, next() { return result; } };
                (async function* () { yield* inner; })().next();
            };
            target.addEventListener('x', () => { if (left-- > 0) descend(); else stop(); });
            """),
#endif
        new("module that a deferred import evaluates", "", Run: ""),
    ];

    [Test]
    public void TheExceptionNeedsNoMoreStackThanTheScript([Values] Interruption interruption, [ValueSource(nameof(_shapes))] Shape shape)
    {
        DedicatedThread.Run(
            () =>
            {
                // The first round compiles methods, which needs stack of its own.
                Descend(interruption, shape, passes: true);
                Descend(interruption, shape, passes: false);

                var script = Descend(interruption, shape, passes: true);
                var exception = Descend(interruption, shape, passes: false);

                TestContext.Out.WriteLine($"STACK {shape} | {interruption} | {script} | {exception}");
                exception.Should().BeLessThan(2 * script);
            },
            maxStackSize: DedicatedThread.LargeStackSize);
    }

#if NET8_0_OR_GREATER
    /// <summary>
    /// With <c>MaxExecutionStackCount</c>, a recursion goes on over many threads and can be far deeper. An error for each
    /// level, or a copy of the stack trace, then takes memory that grows with the square of the depth.
    /// </summary>
    [Test]
    public void TheExceptionNeedsLittleMemoryHoweverDeepItComesFrom(
        [Values("then getter", "next of an async generator", "disposal of an async function")] string name,
        [Values(1_000, 4_000)] int depth)
    {
        var engine = InterruptibleEngine.Create(
            Interruption.HostException,
            static options => options.Constraints.MaxExecutionStackCount = 100_000);
        engine.Execute(_shapes.Single(x => x.Name == name).Script);
        engine.Execute("state.passes = true; descend(10); state.passes = false;");

        var before = GC.GetTotalAllocatedBytes(precise: true);
        Caught.Exception(() => engine.Execute($"descend({depth});")).ShouldBeTheInterruption(Interruption.HostException);
        var allocated = (GC.GetTotalAllocatedBytes(precise: true) - before) / (1024 * 1024);

        TestContext.Out.WriteLine($"MEMORY {name} | {depth} | {allocated} MB");

        // How many threads the recursion takes varies, and the memory with it: up to 45 and 280 MB. An exception that is
        // thrown again after each handler takes 1,010 MB for 1,000 levels, and an error for each level 1,100 MB for 4,000.
        allocated.Should().BeLessThan(500);
    }
#endif

    /// <summary>The bytes of stack that the recursion needs, with or without an interruption at its end.</summary>
    private static long Descend(Interruption interruption, Shape shape, bool passes)
    {
        var engine = InterruptibleEngine.Create(interruption, options =>
        {
            if (interruption == Interruption.StatementLimit)
            {
                options.LimitStatements(20_000);
            }

#if NET8_0_OR_GREATER
            options.UseWebApis(WebApiFeatures.Events);
#endif
        });
        engine.Execute($$"""
            const depth = {{Depth}};
            state.passes = {{(passes ? "true" : "false")}};
            function descendsWhenAwaited(n) {
                return Object.defineProperty(Promise.resolve(1), 'constructor', { get() { descend(n - 1); return Promise; } });
            }
            """);
        engine.Execute(shape.Script);

        engine.Modules.Add("m0", "stop(); export const v = 1;");
        for (var i = 1; i <= Depth; i++)
        {
            engine.Modules.Add($"m{i}", $"import defer * as next from 'm{i - 1}'; next.v; export const v = 1;");
        }

        Exception? failure = null;
        var used = StackUse.Of(() => failure = Caught.Exception(() =>
        {
            if (shape.Run.Length > 0)
            {
                engine.Execute(shape.Run);
            }
            else
            {
                engine.Modules.Import($"m{Depth}");
            }
        }));

        if (passes)
        {
            failure.Should().BeNull();
        }
        else
        {
            failure.ShouldBeTheInterruption(interruption);
        }

        return used;
    }

    private static class StackUse
    {
        /// <summary>Less than <see cref="DedicatedThread.LargeStackSize"/>, and far more than any run here needs.</summary>
        private const int Size = 12 * 1024 * 1024;

        /// <summary>The bytes of stack below this call that <paramref name="action"/> has written to.</summary>
        internal static long Of(Action action)
        {
            var area = Clear();
            action();

            var untouched = 0;
            while (untouched < Size && Marshal.ReadInt64(area, untouched) == 0)
            {
                untouched += sizeof(long);
            }

            return Size - untouched;
        }

        /// <summary>Fills the stack below the caller with zeros, and returns the lowest address.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static IntPtr Clear()
        {
            Span<byte> area = stackalloc byte[Size];
            area.Clear();
            return Unsafe.ByteOffset(ref Unsafe.NullRef<byte>(), ref MemoryMarshal.GetReference(area));
        }
    }
}
