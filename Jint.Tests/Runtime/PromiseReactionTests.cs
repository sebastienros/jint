#nullable enable

using Jint.Native;
using Jint.Native.Promise;

namespace Jint.Tests.Runtime;

/// <summary>
/// What <c>then</c> and <c>await</c> leave on a promise that is still pending
/// (https://tc39.es/ecma262/#sec-performpromisethen), and the jobs its settlement makes of it
/// (https://tc39.es/ecma262/#sec-triggerpromisereactions). The first registration of a promise is stored apart
/// from the ones after it, so every order is pinned for one registration, for two and for many.
/// </summary>
public class PromiseReactionTests
{
    /// <summary>
    /// <c>pending(name)</c> makes a pending promise as a global of that name, which <see cref="Settle"/> settles
    /// from the side the test asks for. <c>observe</c> registers on a promise in one of the three ways that reach a
    /// different lane, and each logs what it saw in the very job its registration made.
    /// </summary>
    private const string Prelude = """
        const log = [];
        const settlers = {};
        function pending(name) {
            globalThis[name] = new Promise((resolve, reject) => { settlers[name] = { resolve, reject }; });
        }
        function observe(kind, name, promise) {
            const fulfilled = value => { log.push(`${name} fulfilled ${value}`); };
            const rejected = reason => { log.push(`${name} rejected ${reason}`); };
            switch (kind) {
                case 't':
                    promise.then(fulfilled, rejected);
                    break;
                case 'a':
                    (async () => {
                        let value;
                        try { value = await promise; } catch (e) { rejected(e); return; }
                        fulfilled(value);
                    })();
                    break;
                case 'g':
                    (async function* () {
                        let value;
                        try { value = await promise; } catch (e) { rejected(e); return; }
                        fulfilled(value);
                    })().next();
                    break;
            }
        }
        """;

    private static Engine CreateEngine()
    {
        var engine = new Engine();
        engine.Execute(Prelude);
        return engine;
    }

    private static string[] Log(Engine engine)
        => engine.Evaluate("log").AsArray().Select(static x => x.AsString()).ToArray();

    /// <summary>
    /// Makes the promise <paramref name="name"/> pending, and returns what settles it: script's own resolving
    /// functions, or the handle a host gets from <see cref="Engine.AdvancedOperations.RegisterPromise"/>.
    /// </summary>
    private static Action<string> Pending(Engine engine, string name, bool rejected, bool byHost)
    {
        if (byHost)
        {
            var promise = engine.Advanced.RegisterPromise();
            engine.SetValue(name, promise.Promise);
            return value =>
            {
                (rejected ? promise.Reject : promise.Resolve)(value);
                engine.Advanced.ProcessTasks();
            };
        }

        engine.Execute($"pending('{name}')");
        return value => engine.Execute($"settlers.{name}.{(rejected ? "reject" : "resolve")}('{value}')");
    }

    public static readonly MatrixTheoryData<string, bool, bool> KindsOfRegistrations = new(
        ["t", "a", "g", "tt", "aa", "ta", "at", "tat", "ata", "gta", "tatgattgaat"],
        [true, false],
        [true, false]);

    [Theory]
    [MemberData(nameof(KindsOfRegistrations))]
    public void RegistrationsOnOnePendingPromiseRunInTheOrderTheyWereMade(string kinds, bool rejected, bool byHost)
    {
        var engine = CreateEngine();
        var settle = Pending(engine, "gate", rejected, byHost);

        for (var i = 0; i < kinds.Length; i++)
        {
            engine.Execute($"observe('{kinds[i]}', '{i}', gate)");
        }

        Log(engine).Should().BeEmpty();
        settle("v");

        // Each exactly once, and only the side that happened.
        var outcome = rejected ? "rejected" : "fulfilled";
        Log(engine).Should().Equal(kinds.Select((_, i) => $"{i} {outcome} v"));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ARegistrationMadeInsideAReactionRunsAfterTheOnesMadeBeforeIt(bool rejected, bool byHost)
    {
        var engine = CreateEngine();
        var settle = Pending(engine, "gate", rejected, byHost);
        engine.Execute("pending('other')");

        engine.Execute($$"""
            const either = (promise, reaction) => { promise.then(reaction, reaction); };
            observe('t', 'other 1', other);
            either(gate, () => {
                log.push('first');
                // On the promise being settled, whose other jobs are already queued, and on one still pending.
                observe('t', 'nested then', gate);
                observe('a', 'nested await', gate);
                observe('a', 'other 2', other);
                observe('t', 'other 3', other);
            });
            (async () => {
                try { await gate; } catch { }
                log.push('second');
                observe('t', 'nested in await', gate);
                observe('t', 'other 4', other);
            })();
            either(gate, () => { log.push('third'); settlers.other.{{(rejected ? "reject" : "resolve")}}('w'); });
            either(gate, () => { log.push('fourth'); observe('t', 'other 5', other); });
            """);

        settle("v");

        var outcome = rejected ? "rejected" : "fulfilled";
        Log(engine).Should().Equal(
            "first",
            "second",
            "third",
            "fourth",
            $"nested then {outcome} v",
            $"nested await {outcome} v",
            $"nested in await {outcome} v",
            $"other 1 {outcome} w",
            $"other 2 {outcome} w",
            $"other 3 {outcome} w",
            $"other 4 {outcome} w",
            $"other 5 {outcome} w");
    }

    /// <summary>
    /// A registration with a handler for one side only or for none, where a value that cannot be called counts as none:
    /// the side without a handler passes through to the derived promise
    /// (https://tc39.es/ecma262/#sec-newpromisereactionjob step 1.e), one job after the registration's own.
    /// </summary>
    [Theory]
    [InlineData(false, new[]
    {
        "then v", "finally", "after then 1", "after catch v", "after nothing v", "after not callable v", "last v",
        "after finally v",
    })]
    [InlineData(true, new[]
    {
        "catch v", "finally", "last v", "after then !v", "after catch 2", "after nothing !v", "after not callable !v",
        "after finally !v",
    })]
    public void AMissingHandlerPassesTheSettlementOnToTheDerivedPromise(bool rejected, string[] expected)
    {
        var engine = CreateEngine();
        var settle = Pending(engine, "gate", rejected, byHost: false);

        engine.Execute("""
            const after = (name, promise) => {
                promise.then(v => { log.push(`after ${name} ${v}`); }, e => { log.push(`after ${name} !${e}`); });
            };
            after('then', gate.then(v => { log.push(`then ${v}`); return 1; }));
            after('catch', gate.catch(e => { log.push(`catch ${e}`); return 2; }));
            after('nothing', gate.then());
            after('not callable', gate.then(5, {}));
            after('finally', gate.finally(() => { log.push('finally'); }));
            gate.then(undefined, e => { log.push(`last ${e}`); });
            gate.then().then(v => { log.push(`last ${v}`); }, () => { });
            """);

        settle("v");

        Log(engine).Should().Equal(expected);
    }

    /// <summary>
    /// A registration handles the promise it is made on and nothing else: what is reported is each derived promise
    /// that nobody handles, in the order of the registrations.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void ARejectionIsReportedOnlyForThePromisesNobodyRegisteredOn(int registrations)
    {
        var engine = CreateEngine();
        var reports = new List<JsValue>();
        engine.Advanced.PromiseRejectionTracker += (_, args) =>
        {
            args.Operation.Should().Be(PromiseRejectionOperation.Reject);
            reports.Add(args.Promise);
        };
        var settle = Pending(engine, "gate", rejected: true, byHost: false);

        var expected = new List<JsValue>();
        for (var i = 0; i < registrations; i++)
        {
            expected.Add(engine.Evaluate("gate.then(() => { })"));
        }

        if (registrations == 0)
        {
            expected.Add(engine.Evaluate("gate"));
        }

        settle("v");

        reports.Should().HaveCount(expected.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            reports[i].Should().BeSameAs(expected[i]);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(5)]
    public void ASettlementFromBeforeARestoreRunsNoRegistration(int registrations)
    {
        var engine = CreateEngine();
        var ran = 0;
        engine.SetValue("ran", new Action(() => ran++));
        var gate = engine.Advanced.RegisterPromise();
        engine.SetValue("gate", gate.Promise);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        for (var i = 0; i < registrations; i++)
        {
            engine.Execute(i % 2 == 0 ? "gate.then(() => ran())" : "(async () => { await gate; ran(); })()");
        }

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        gate.Resolve("v");
        engine.Advanced.ProcessTasks();

        ran.Should().Be(0);
        engine.EventLoop.IsEmpty.Should().BeTrue();
    }

    public static readonly MatrixTheoryData<string, string, bool> KindsAroundARestore = new(
        ["t", "a", "g", "tt", "ta", "ag", "gta"],
        ["", "t", "at"],
        [true, false]);

    /// <summary>
    /// The promise outlives the restore, and script of the next cycle settles it. Each registration belongs to the
    /// cycle it was made in, wherever the promise keeps it: the first one apart, the ones after it in the list.
    /// </summary>
    [Theory]
    [MemberData(nameof(KindsAroundARestore))]
    public void OnlyTheRegistrationsMadeAfterARestoreRunWhenThePromiseSettlesAfterIt(string before, string after, bool rejected)
    {
        var engine = CreateEngine();
        var settle = Pending(engine, "gate", rejected, byHost: false);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        for (var i = 0; i < before.Length; i++)
        {
            engine.Execute($"observe('{before[i]}', 'before {i}', gate)");
        }

        engine.Advanced.RestoreGlobalSnapshot(snapshot);
        for (var i = 0; i < after.Length; i++)
        {
            engine.Execute($"observe('{after[i]}', 'after {i}', gate)");
        }

        settle("v");

        var outcome = rejected ? "rejected" : "fulfilled";
        Log(engine).Should().Equal(after.Select((_, i) => $"after {i} {outcome} v"));
        engine.EventLoop.IsEmpty.Should().BeTrue();
    }

    /// <summary>
    /// Only one of the two handlers can ever run, so the one registration most promises see costs one object and no list.
    /// Each has an object header and the cycle, which is three words. An <c>await</c> adds its
    /// continuation, and a <c>then</c> its capability with both handlers on a pending promise, or with the one that will
    /// run on a settled one.
    /// </summary>
    [Theory]
    [InlineData(true, false, 4)]
    [InlineData(false, false, 6)]
#if !NETFRAMEWORK // whose queue allocates for the jobs of settled promises each time
    [InlineData(true, true, 4)]
    [InlineData(false, true, 5)]
#endif
    public void TheFirstRegistrationOnAPromiseAllocatesOneObject(bool awaited, bool settled, int words)
    {
        const int Count = 1000;

        var engine = new Engine();
        var handler = engine.Evaluate("(() => { })");
        var continuation = new VoidPromiseContinuation(onFulfilled: null, onRejected: null, waiter: null);
        var promises = new JsPromise[Count];
        for (var i = 0; i < promises.Length; i++)
        {
            promises[i] = new JsPromise(engine);
            if (settled)
            {
                // The first round makes the job queue large enough for the one that is measured.
                promises[i].Resolve(JsNumber.Create(1));
                Register(engine, promises[i]);
            }
        }

        engine.RunAvailableContinuations();
        Register(engine, promises[0]);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 1; i < promises.Length; i++)
        {
            Register(engine, promises[i]);
        }

        var perRegistration = (GC.GetAllocatedBytesForCurrentThread() - before) / (promises.Length - 1);
        perRegistration.Should().BeInRange(1, words * IntPtr.Size);

        void Register(Engine e, JsPromise promise)
        {
            if (awaited)
            {
                PromiseOperations.PerformPromiseThen(e, promise, continuation);
            }
            else
            {
                PromiseOperations.PerformPromiseThen(e, promise, handler, handler, resultCapability: null);
            }
        }
    }
}
