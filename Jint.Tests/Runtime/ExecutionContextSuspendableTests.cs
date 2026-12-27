#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins that an execution context belongs to at most one suspendable: of <c>ExecutionContext.Generator</c>,
/// <c>AsyncFunction</c> and <c>AsyncGenerator</c>, no two are set at once. A call starts a context with none of them
/// (<c>Function.PrepareForOrdinaryCall</c>, https://tc39.es/ecma262/#sec-prepareforordinarycall), and the start of a
/// generator, an async function or an async generator sets its own on that one.
/// </summary>
public class ExecutionContextSuspendableTests
{
    private const string None = "none";
    private const string Generator = "Generator";
    private const string AsyncFunction = "AsyncFunction";
    private const string AsyncGenerator = "AsyncGenerator";

    /// <summary>
    /// Every kind of frame starts every other kind, before and after it was suspended itself.
    /// </summary>
    [Test]
    public void AFrameStartedFromAnotherCarriesOnlyItsOwnSuspendable(
        [Values(None, Generator, AsyncFunction, AsyncGenerator)] string outer,
        [Values(None, Generator, AsyncFunction, AsyncGenerator)] string inner)
    {
        var engine = CreateProbedEngine(out var seen);

        engine.Execute($$"""
            {{Declare("inner", inner, "")}}
            {{Declare("outer", outer, Run("inner", inner))}}
            var finished = false;
            (async () => { await {{Run("outer", outer)}}; finished = true; })();
            """);

        engine.Evaluate("finished").AsBoolean().Should().BeTrue();
        seen.Should().OnlyContain(x => x.Expected == x.Actual);
        seen.Select(x => x.Expected).Should().Contain([outer, inner]);
    }

    private static string Declare(string name, string kind, string nested)
    {
        var (keyword, suspend) = kind switch
        {
            Generator => ("function*", "yield 1;"),
            AsyncFunction => ("async function", "await 1;"),
            AsyncGenerator => ("async function*", "yield 1; await 1;"),
            _ => ("function", ""),
        };

        // What only an async frame can hold: it is suspended by the loop's step, by the close of the iterator and by
        // the disposal, and not by an await or a yield of its own.
        var asyncOnly = kind is AsyncFunction or AsyncGenerator
            ? $$"""
                for await (const v of [1, 2]) { probe('{{kind}}'); }
                for await (const v of closable()) { probe('{{kind}}'); break; }
                probe('{{kind}}');
                { await using r = { async [Symbol.asyncDispose]() { probe('{{AsyncFunction}}'); await 1; probe('{{AsyncFunction}}'); } }; probe('{{kind}}'); }
                """
            : "";

        return $$"""
            {{keyword}} {{name}}(p = probe('{{(kind == AsyncFunction ? AsyncFunction : None)}}')) {
                async function* closable() { try { yield 1; } finally { probe('{{AsyncGenerator}}'); await 1; probe('{{AsyncGenerator}}'); } }
                probe('{{kind}}');
                {{nested}};
                {{suspend}}
                probe('{{kind}}');
                {{nested}};
                try { {{suspend}} probe('{{kind}}'); throw 1; } catch { {{suspend}} probe('{{kind}}'); } finally { {{suspend}} probe('{{kind}}'); }
                {{asyncOnly}}
                eval("probe('{{None}}')");
                ({ get g() { probe('{{None}}'); return 1; } }).g;
                class C { static f = probe('{{None}}'); static { probe('{{None}}'); } constructor() { probe('{{None}}'); } }
                new C();
                (() => probe('{{None}}'))();
                (async () => probe('{{AsyncFunction}}'))();
                Promise.resolve().then(() => probe('{{None}}'));
                probe('{{kind}}');
            }
            """;
    }

    private static string Run(string name, string kind) => kind switch
    {
        Generator => $"[...{name}()]",
        AsyncGenerator => $"(async () => {{ for await (const v of {name}()) {{ probe('{AsyncFunction}'); }} }})()",
        _ => $"{name}()",
    };

    [Test]
    public void AModuleThatAwaitsCarriesOnlyItsOwnSuspendable()
    {
        var engine = CreateProbedEngine(out var seen);
        engine.Modules.Add("main", $$"""
            probe('{{AsyncFunction}}');
            function* g() { probe('{{Generator}}'); yield 1; probe('{{Generator}}'); }
            [...g()];
            await 1;
            probe('{{AsyncFunction}}');
            for await (const v of g()) { probe('{{AsyncFunction}}'); }
            export const finished = true;
            """);

        engine.Modules.Import("main").Get("finished").AsBoolean().Should().BeTrue();
        seen.Should().OnlyContain(x => x.Expected == x.Actual);
        seen.Select(x => x.Actual).Should().Equal(AsyncFunction, Generator, Generator, AsyncFunction, Generator, AsyncFunction, Generator);
    }

    /// <summary>
    /// An engine whose <c>probe(expected)</c> notes which suspendables the context of its caller carries. A call of a
    /// CLR function starts no context.
    /// </summary>
    private static Engine CreateProbedEngine(out List<(string Expected, string Actual)> seen)
    {
        // The limit ends a script that a frame with a wrong suspendable would never finish.
        var engine = new Engine(options => options.LimitStatements(100_000));
        var probes = seen = [];
        engine.SetValue("probe", new Action<string>(expected =>
        {
            ref readonly var context = ref engine.ExecutionContext;
            var set = new List<string>();
            if (context.Generator is not null)
            {
                set.Add(Generator);
            }

            if (context.AsyncFunction is not null)
            {
                set.Add(AsyncFunction);
            }

            if (context.AsyncGenerator is not null)
            {
                set.Add(AsyncGenerator);
            }

            probes.Add((expected, set.Count == 0 ? None : string.Join("+", set)));
        }));

        return engine;
    }
}
