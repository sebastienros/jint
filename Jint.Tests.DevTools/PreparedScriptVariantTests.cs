using System.Text;
using Jint.DevTools;
using Jint.Tests.DevTools.Session;

namespace Jint.Tests.DevTools;

/// <summary>
/// An automation client sends its injected script to every new document, and the text differs from the last one
/// only in a frame sequence number near its end. The cache answers such a text by deriving from the one it holds
/// rather than by parsing it again.
/// </summary>
/// <remarks>
/// Non-parallelizable because the parse and derivation counters are process-wide and these tests assert on their
/// deltas; every text is unique to its test, so nothing another test cached can be a sibling of one here.
/// </remarks>
[NonParallelizable]
public sealed class PreparedScriptVariantTests
{
    // f0 .. f(FunctionCount - 1) add their index to their argument, so the chain sums 0 .. FunctionCount - 1.
    private const int FunctionCount = 120;
    private const int Total = FunctionCount * (FunctionCount - 1) / 2;

    [Test]
    public async Task AnInjectedScriptThatDiffersOnlyInItsFrameSequenceIsParsedOnce()
    {
        await using var session = await AttachedSession.CreateAsync();
        var body = Body();
        var (parses, derivations) = (PreparedScriptCache.Parses, PreparedScriptCache.Derivations);

        (await session.EvaluateAsync(Injected(body, 1))).GetProperty("value").GetInt32().Should().Be(100_000 + Total);
        (await session.EvaluateAsync(Injected(body, 2))).GetProperty("value").GetInt32().Should().Be(200_000 + Total);

        (PreparedScriptCache.Parses - parses).Should().Be(1);
        (PreparedScriptCache.Derivations - derivations).Should().Be(1);

        // One more digit is a different length, which no cached text has: that one is parsed.
        (await session.EvaluateAsync(Injected(body, 10))).GetProperty("value").GetInt32().Should().Be(1_000_000 + Total);

        (PreparedScriptCache.Parses - parses).Should().Be(2);
        (PreparedScriptCache.Derivations - derivations).Should().Be(1);
    }

    [Test]
    public void ADerivedScriptSharesItsSiblingsTreeAndIsCachedItself()
    {
        var body = Body();
        var first = PreparedScriptCache.GetOrPrepare(Injected(body, 1), null, 0, strict: false, retainSourceText: true);
        var (parses, derivations) = (PreparedScriptCache.Parses, PreparedScriptCache.Derivations);

        var second = PreparedScriptCache.GetOrPrepare(Injected(body, 2), null, 0, strict: false, retainSourceText: true);

        (PreparedScriptCache.Parses - parses).Should().Be(0);
        (PreparedScriptCache.Derivations - derivations).Should().Be(1);
        second.Program.Should().NotBeSameAs(first.Program);
        FirstFunction(second.Program!).Should().BeSameAs(FirstFunction(first.Program!));
        new Engine().Evaluate(second).AsNumber().Should().Be(200_000 + Total);
        new Engine().Evaluate(first).AsNumber().Should().Be(100_000 + Total);

        PreparedScriptCache.GetOrPrepare(Injected(body, 2), null, 0, strict: false, retainSourceText: true).Program
            .Should().BeSameAs(second.Program);
        (PreparedScriptCache.Derivations - derivations).Should().Be(1);
    }

    [Test]
    public void OnlyAScriptPreparedTheSameWayIsASibling()
    {
        var body = Body();
        PreparedScriptCache.GetOrPrepare(Injected(body, 1), "a.js", 0, strict: false, retainSourceText: false);
        var (parses, derivations) = (PreparedScriptCache.Parses, PreparedScriptCache.Derivations);

        PreparedScriptCache.GetOrPrepare(Injected(body, 2), "b.js", 0, strict: false, retainSourceText: false);
        PreparedScriptCache.GetOrPrepare(Injected(body, 3), "a.js", 0, strict: true, retainSourceText: false);
        PreparedScriptCache.GetOrPrepare(Injected(body, 4), "a.js", 0, strict: false, retainSourceText: true);
        PreparedScriptCache.GetOrPrepare(Injected(body, 5), "a.js", 30, strict: false, retainSourceText: false);

        (PreparedScriptCache.Parses - parses).Should().Be(4);
        (PreparedScriptCache.Derivations - derivations).Should().Be(0);
    }

    [Test]
    public void AScriptBelowTheThresholdIsParsed()
    {
        var unique = Guid.NewGuid().ToString("N");
        string Small(int seq) => "var small" + unique + " = { frameSeq: " + seq + " };" + new string(' ', PreparedScriptCache.MinimumLength);
        PreparedScriptCache.GetOrPrepare(Small(1), null, 0, false, false);
        var (parses, derivations) = (PreparedScriptCache.Parses, PreparedScriptCache.Derivations);

        PreparedScriptCache.GetOrPrepare(Small(2), null, 0, false, false);

        Small(2).Length.Should().BeLessThan(PreparedScriptCache.VariantMinimumLength);
        (PreparedScriptCache.Parses - parses).Should().Be(1);
        (PreparedScriptCache.Derivations - derivations).Should().Be(0);
    }

    /// <summary>A body above the threshold whose first line is unique to the calling test.</summary>
    private static string Body()
    {
        var text = new StringBuilder();
        text.Append("// ").Append(Guid.NewGuid().ToString("N")).Append('\n');
        text.Append("function f0(x) { return x; }\n");
        for (var i = 1; i < FunctionCount; i++)
        {
            text.Append("function f").Append(i).Append("(x) { return f").Append(i - 1).Append("(x) + ").Append(i).Append("; }\n");
        }

        text.Append("function run(o) { return o.frameSeq * 100000 + f").Append(FunctionCount - 1).Append("(0); }\n");
        text.Length.Should().BeGreaterThan(PreparedScriptCache.VariantMinimumLength);
        return text.ToString();
    }

    /// <summary>The shape Playwright's injected script has: one function, called with an options object.</summary>
    private static string Injected(string body, int frameSeq)
        => "(() => {\n" + body + "return run({\"isUnderTest\":false,\"sdkLanguage\":\"csharp\",\"frameSeq\":" + frameSeq
           + ",\"testIdAttributeName\":\"data-testid\",\"customEngines\":[]});\n})();";

    private static Acornima.Ast.Node? FirstFunction(Acornima.Ast.Node node)
    {
        if (node is Acornima.Ast.FunctionDeclaration)
        {
            return node;
        }

        foreach (var child in node.ChildNodes)
        {
            if (FirstFunction(child) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
