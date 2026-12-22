#nullable enable

using System.Reflection;
using System.Text.RegularExpressions;
using Range = Acornima.Range;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Engine.TryPrepareScriptVariant</c> prepares a text that differs from an already prepared one only inside one
/// numeric or string literal, by copying the path from the root to that literal and sharing every other subtree.
/// The contract is parse equivalence: the derived tree is what <c>Engine.PrepareScript</c> would have built from the
/// new text — the same node types, the same <see cref="Node.Range"/> and <see cref="Node.Location"/> everywhere, the
/// literal's value and raw text from the new text — and running it is indistinguishable from running a fresh parse.
/// Every test therefore compares against a fresh parse rather than against hand-written expectations.
/// </summary>
/// <remarks>
/// The literal grammars the derivation accepts are the plain decimal integer
/// (https://tc39.es/ecma262/#sec-literals-numeric-literals) and a string literal without an escape
/// (https://tc39.es/ecma262/#sec-literals-string-literals); everything else declines, and a declined text is parsed
/// as it always was.
/// </remarks>
public class PreparedScriptVariantTests
{
    private const string Source = "variant.js";

    private const string Options1 = """{"isUnderTest":false,"name":"alpha","frameSeq":1}""";
    private const string Options2 = """{"isUnderTest":false,"name":"alpha","frameSeq":2}""";

    [Test]
    public void AnIntegerThatChangesIsDerivedAndMatchesAFreshParse(
        [Values] bool retainSourceText, [Values] bool strict, [Values] bool staticAnalysis)
    {
        var options = Options(retainSourceText, staticAnalysis);

        var (sibling, variant) = AssertDerives(Script(Options1), Script(Options2), strict, options);

        Observe(variant).Should().Contain("\"frameSeq\":2");
        Observe(sibling).Should().Contain("\"frameSeq\":1");
    }

    [Test]
    public void AStringThatChangesIsDerivedAndMatchesAFreshParse(
        [Values] bool retainSourceText, [Values] bool strict, [Values] bool staticAnalysis)
    {
        var options = Options(retainSourceText, staticAnalysis);
        var changed = Options1.Replace("alpha", "bravo");

        var (_, variant) = AssertDerives(Script(Options1), Script(changed), strict, options);

        Observe(variant).Should().Contain("\"name\":\"bravo\"");
    }

    [Test]
    public void ALiteralInsideANestedFunctionPutsThatFunctionOnThePath([Values] bool staticAnalysis)
    {
        var options = Options(retainSourceText: true, staticAnalysis);

        var (sibling, variant) = AssertDerives(Script(label: "LABEL1"), Script(label: "LABEL2"), strict: false, options);

        // The function the literal is in answers toString() from the new text, the one beside it is the very node the
        // sibling has, and the sibling still answers from its own text.
        var observed = Observe(variant);
        observed.Should().Contain("function label() { return \\\"LABEL2\\\"; }");
        Observe(sibling).Should().Contain("function label() { return \\\"LABEL1\\\"; }");
        FindFunction(variant.Program!, "label").Should().NotBeSameAs(FindFunction(sibling.Program!, "label"));
        FindFunction(variant.Program!, "add").Should().BeSameAs(FindFunction(sibling.Program!, "add"));
        FindFunction(variant.Program!, "explode").Should().BeSameAs(FindFunction(sibling.Program!, "explode"));
    }

    [Test]
    public void AVariantOfAVariantIsDerivedToo()
    {
        var options = Options(retainSourceText: true, staticAnalysis: true);
        var first = Engine.PrepareScript(Script(Options1), Source, options: options);

        Engine.TryPrepareScriptVariant(first, Script(Options1), Script(Options2), options, out var second).Should().BeTrue();
        var third = Script(Options1.Replace(":1}", ":3}"));
        Engine.TryPrepareScriptVariant(second, Script(Options2), third, options, out var derived).Should().BeTrue();

        AssertEquivalent(derived.Program!, Engine.PrepareScript(third, Source, options: options).Program!);
        Observe(derived).Should().Be(Observe(Engine.PrepareScript(third, Source, options: options)));
    }

    [Test]
    public void AScriptStartingOnALaterLineIsDerivedWithItsOffset([Values] bool retainSourceText)
    {
        var options = new ScriptPreparationOptions
        {
            ParsingOptions = new ScriptParsingOptions { RetainFunctionSourceText = retainSourceText, SourceOffset = Position.From(30, 4) },
        };

        var (_, variant) = AssertDerives(Script(Options1), Script(Options2), strict: false, options);

        Observe(variant).Should().Contain(Source + ":32:");
    }

    [Test]
    public void AClassWithoutAConstructorAnswersToStringFromTheNewText()
    {
        const string Template = """
            class Greeter { greet() { return "WORD"; } }
            var api = { total: new Greeter().greet(), text: String(Greeter) };
            """;
        var options = Options(retainSourceText: true, staticAnalysis: true);

        var (_, variant) = AssertDerives(Template.Replace("WORD", "hello"), Template.Replace("WORD", "howdy"), strict: false, options);

        var engine = new Engine();
        engine.Execute(variant);
        engine.Evaluate("api.text").AsString().Should().Be("class Greeter { greet() { return \"howdy\"; } }");
    }

    [Test]
    public void ALiteralInAnExplicitConstructorIsDerived()
    {
        const string Template = """
            class Greeter { constructor() { this.word = "WORD"; } greet() { return this.word; } }
            var api = { total: new Greeter().greet(), text: String(Greeter) };
            """;
        var options = Options(retainSourceText: true, staticAnalysis: true);

        var (_, variant) = AssertDerives(Template.Replace("WORD", "hello"), Template.Replace("WORD", "howdy"), strict: false, options);

        var engine = new Engine();
        engine.Execute(variant);
        engine.Evaluate("api.text").AsString().Should().Contain("this.word = \"howdy\"");
    }

    [Test]
    public void AnErrorThrownAfterTheLiteralReportsTheFreshParsesPositions()
    {
        const string Template = """
            var options = { seq: SEQ };
            function fail() {
                throw new Error("at " + options.seq);
            }
            var stack; try { fail(); } catch (e) { stack = e.message + "|" + e.stack; }
            """;
        var options = Options(retainSourceText: false, staticAnalysis: true);

        var (_, variant) = AssertDerives(Template.Replace("SEQ", "4"), Template.Replace("SEQ", "5"), strict: true, options);

        var engine = new Engine();
        engine.Execute(variant);
        var stack = engine.Evaluate("stack").AsString();
        stack.Should().StartWith("at 5|");
        stack.Should().Contain(Source + ":3:");
    }

    [TestCase("1", "10", TestName = "a literal whose digit count changes")]
    [TestCase("[1, 2]", "[3, 4]", TestName = "a window spanning two tokens")]
    [TestCase("alpha", "alphb", TestName = "a window inside an identifier")]
    [TestCase("`abc`", "`abd`", TestName = "a window inside a template literal")]
    [TestCase("/abc/", "/abd/", TestName = "a window inside a regular expression literal")]
    [TestCase("1 // note A", "1 // note B", TestName = "a window inside a comment")]
    [TestCase("1 /* note A */", "1 /* note B */", TestName = "a window inside a block comment")]
    [TestCase("1.5", "1.6", TestName = "a decimal fraction")]
    [TestCase("1e5", "1e6", TestName = "an exponent")]
    [TestCase("0x1F", "0x2F", TestName = "a hexadecimal literal")]
    [TestCase("10", "01", TestName = "a leading zero")]
    [TestCase("1_000", "2_000", TestName = "a numeric separator")]
    [TestCase("10n", "20n", TestName = "a big integer")]
    [TestCase("1234567890123456", "1234567890123457", TestName = "an integer too long to be exact by construction")]
    [TestCase("\"a\\nb\"", "\"a\\nc\"", TestName = "a string with an escape")]
    [TestCase("\"ab\"", "\"a\\\"", TestName = "a string that gains a backslash")]
    [TestCase("\"abc\"", "\"a\"c\"", TestName = "a string that gains its own quote")]
    [TestCase("\"abc\"", "'abc\"", TestName = "a string whose quote changes")]
    [TestCase("\"abc\"", "\"a\u2028c\"", TestName = "a string that gains a line separator")]
    [TestCase("\"a\u2029c\"", "\"abc\"", TestName = "a string that loses a paragraph separator")]
    [TestCase("({ \"a\": 1 })", "({ \"b\": 1 })", TestName = "an object literal key")]
    [TestCase("({ 1: 1 })", "({ 2: 1 })", TestName = "a numeric object literal key")]
    [TestCase("({ __proto__: 1, \"__proto_X\": 2 })", "({ __proto__: 1, \"__proto__\": 2 })", TestName = "a key that would become a duplicate __proto__")]
    [TestCase("({ [1]() { return 1; } })", "({ [2]() { return 1; } })", TestName = "a computed method key")]
    [TestCase("(class { \"constructoX\"() {} })", "(class { \"constructor\"() {} })", TestName = "a class element key")]
    [TestCase("(class { constructor() {} m() { return 1; } })", "(class { constructor() {} m() { return 2; } })", TestName = "a class whose constructor is not on the path")]
    [TestCase("(async function* () { return 1; })", "(async function* () { return 2; })", TestName = "an async generator on the path")]
    public void DeclinesAndThePreparationIsLeftToAParse(string before, string after)
    {
        var options = Options(retainSourceText: true, staticAnalysis: true);
        var beforeText = "var x = " + before + ";\nvar y = 1;";
        var afterText = "var x = " + after + ";\nvar y = 1;";

        Declines(beforeText, afterText, options);
    }

    [Test]
    public void DeclinesADirective()
    {
        var options = Options(retainSourceText: true, staticAnalysis: true);

        Declines("function f() { \"use strict\"; return 1; }", "function f() { \"use stricx\"; return 1; }", options);
        Declines("\"use strict\"; var y = 1;", "\"use stricx\"; var y = 1;", options);
    }

    [Test]
    public void DeclinesIdenticalTexts()
    {
        Declines(Script(Options1), Script(Options1), Options(retainSourceText: true, staticAnalysis: true));
    }

    [Test]
    public void DeclinesWhenReferencedGlobalsAreCollected()
    {
        Declines(Script(Options1), Script(Options2), new ScriptPreparationOptions { CollectReferencedGlobals = true });
    }

    [Test]
    public void DerivingWritesNothingOnTheSiblingsTree()
    {
        var options = Options(retainSourceText: true, staticAnalysis: true);
        var sibling = Engine.PrepareScript(Script(Options1), Source, options: options);
        new Engine().Execute(sibling);
        var before = UserDataOf(sibling.Program!);

        Engine.TryPrepareScriptVariant(sibling, Script(Options1), Script(Options2), options, out var variant).Should().BeTrue();
        new Engine().Execute(variant);

        var after = UserDataOf(sibling.Program!);
        after.Should().HaveCount(before.Count);
        for (var i = 0; i < before.Count; i++)
        {
            after[i].UserData.Should().BeSameAs(before[i].UserData, "{0} at {1} is shared with the variant", before[i].Node.Type, before[i].Node.Range);
        }

        Observe(sibling).Should().Contain("\"frameSeq\":1");
    }

    [Test]
    public void TheVariantRetainsItsOwnSourceText()
    {
        var options = Options(retainSourceText: true, staticAnalysis: true);
        var (_, variant) = AssertDerives(Script(Options1), Script(Options2), strict: false, options);

        new Engine().Advanced.TryGetSourceText(variant.Program!, out var text).Should().BeTrue();
        text.Should().Be(Script(Options2));
    }

    private static (Prepared<Script> Sibling, Prepared<Script> Variant) AssertDerives(
        string siblingText, string text, bool strict, ScriptPreparationOptions options)
    {
        var sibling = Engine.PrepareScript(siblingText, Source, strict, options);

        Engine.TryPrepareScriptVariant(sibling, siblingText, text, options, out var variant).Should().BeTrue();

        var fresh = Engine.PrepareScript(text, Source, strict, options);
        AssertEquivalent(variant.Program!, fresh.Program!);
        variant.Program.Should().NotBeSameAs(sibling.Program);

        // Only the path from the root to the literal is new: one node per level, everything else is the sibling's.
        var siblingNodes = new HashSet<Node>(UserDataOf(sibling.Program!).Select(x => x.Node), ReferenceComparer.Instance);
        var newNodes = UserDataOf(variant.Program!).Select(x => x.Node).Where(node => !siblingNodes.Contains(node)).ToList();
        newNodes.Should().HaveCountLessThan(16).And.HaveCountGreaterThan(1);
        newNodes.Count.Should().BeLessThan(siblingNodes.Count);
        Observe(variant).Should().Be(Observe(fresh));
        return (sibling, variant);
    }

    private static void Declines(string siblingText, string text, ScriptPreparationOptions options)
    {
        var sibling = Engine.PrepareScript(siblingText, Source, options: options);

        Engine.TryPrepareScriptVariant(sibling, siblingText, text, options, out var variant).Should().BeFalse();
        variant.IsValid.Should().BeFalse();
    }

    private static ScriptPreparationOptions Options(bool retainSourceText, bool staticAnalysis) => new()
    {
        ParsingOptions = new ScriptParsingOptions { RetainFunctionSourceText = retainSourceText },
        StaticAnalysis = staticAnalysis,
    };

    /// <summary>
    /// The shape an automation client's injected script has: a function wrapping a body, called with an options
    /// object whose integer changes between documents.
    /// </summary>
    private static string Script(string options = Options1, string label = "LABEL1") => $$"""
        var iife = function () {
            function add(a, b) { return a + b; }
            function fail(message) { throw new Error(message); }
            function label() { return "{{label}}"; }
            var options = {{options}};
            function explode() { return fail("boom " + options.name); }
            var total = 0;
            for (var i = 0; i < 10; i++) { total = add(total, i); }
            return { total: total, add: add, fail: fail, label: label, explode: explode, options: options };
        };
        var api = iife();
        """;

    /// <summary>Everything a script can see of a program it ran: values, an error's stack, and source text.</summary>
    private static string Observe(Prepared<Script> prepared)
    {
        var engine = new Engine();
        engine.Execute(prepared);
        return engine.Evaluate("""
            (function () {
                if (typeof api === 'undefined' || typeof api.explode !== 'function') {
                    return typeof api === 'undefined' ? 'no api' : JSON.stringify(api);
                }
                var stack;
                try { api.explode(); } catch (e) { stack = e.stack; }
                return JSON.stringify({
                    total: api.total, label: api.label(), options: api.options, stack: stack,
                    iife: String(iife), add: String(api.add), labelText: String(api.label), explode: String(api.explode)
                });
            })()
            """).AsString();
    }

    private static Node? FindFunction(Node node, string name)
    {
        if (node is FunctionDeclaration declaration && string.Equals(declaration.Id?.Name, name, StringComparison.Ordinal))
        {
            return node;
        }

        foreach (var child in node.ChildNodes)
        {
            if (FindFunction(child, name) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private sealed class ReferenceComparer : IEqualityComparer<Node>
    {
        public static readonly ReferenceComparer Instance = new();

        public bool Equals(Node? x, Node? y) => ReferenceEquals(x, y);

        public int GetHashCode(Node obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }

    private static List<(Node Node, object? UserData)> UserDataOf(Node root)
    {
        var all = new List<(Node, object?)>();
        Collect(root);
        return all;

        void Collect(Node node)
        {
            all.Add((node, node.UserData));
            foreach (var child in node.ChildNodes)
            {
                Collect(child);
            }
        }
    }

    /// <summary>
    /// Node for node: the same type, positions and scalar properties, and the same kind of analysis state.
    /// </summary>
    private static void AssertEquivalent(Node derived, Node fresh)
    {
        derived.GetType().Should().Be(fresh.GetType());
        var at = $"{fresh.Type} at {fresh.Range}";
        derived.Range.Should().Be(fresh.Range, at);
        derived.Location.Should().Be(fresh.Location, at);
        (derived.UserData?.GetType().FullName).Should().Be(fresh.UserData?.GetType().FullName, at);

        if (derived is Statement derivedStatement)
        {
            (derivedStatement.LabelSet?.Name).Should().Be(((Statement) fresh).LabelSet?.Name, at);
        }

        foreach (var property in ScalarProperties(derived.GetType()))
        {
            var derivedValue = property.GetValue(derived);
            var freshValue = property.GetValue(fresh);
            if (derivedValue is Regex derivedRegex)
            {
                derivedRegex.ToString().Should().Be(freshValue?.ToString(), at);
                continue;
            }

            derivedValue.Should().Be(freshValue, $"{property.Name} of {at}");
        }

        var derivedChildren = derived.ChildNodes.ToList();
        var freshChildren = fresh.ChildNodes.ToList();
        derivedChildren.Should().HaveCount(freshChildren.Count, at);
        for (var i = 0; i < freshChildren.Count; i++)
        {
            AssertEquivalent(derivedChildren[i], freshChildren[i]);
        }
    }

    private static IEnumerable<PropertyInfo> ScalarProperties(Type type)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (!property.CanRead || property.GetIndexParameters().Length > 0 || property.PropertyType.IsByRef)
            {
                continue;
            }

            if (property.Name is nameof(Node.UserData) or nameof(Node.Range) or nameof(Node.Location) or nameof(Node.TypeText))
            {
                continue;
            }

            var propertyType = property.PropertyType;
            if (propertyType.IsPrimitive || propertyType.IsEnum || propertyType == typeof(string) || propertyType == typeof(Range)
                || (property.DeclaringType == typeof(Literal) && propertyType == typeof(object)))
            {
                yield return property;
            }
        }
    }
}
