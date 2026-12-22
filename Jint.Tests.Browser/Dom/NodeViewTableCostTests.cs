#nullable enable

using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jint.Browser.Dom;
using Jint.Browser.Dom.Collections;
using Jint.Browser.Runtime;
using AwesomeAssertions.Execution;
using Jint.HtmlParser;

namespace Jint.Tests.Browser.Dom;

/// <summary>
/// Where a node's views are kept. A <see cref="ConditionalWeakTable{TKey,TValue}"/> entry is a GC dependent
/// handle that every collection has to scan, and a page that reads <c>childNodes</c>, <c>children</c>,
/// <c>attributes</c> and <c>classList</c> on most of the nodes it touches used to pay several per node (the
/// view, its wrapper, the native cursor behind <c>childNodes</c>) and to churn them on every render.
/// </summary>
/// <remarks>
/// <para>
/// <b>What is asserted.</b> That reading the four views on every element of a page leaves no entry keyed on
/// those nodes in any of the view classes' own tables, and, on a page runtime, none in the engine's wrapper
/// table keyed on a view. Standalone <c>DomBindings</c> keep the wrapper table on purpose, so a host-retained
/// native node can never keep a disposed engine alive; the same reads there leave exactly one wrapper entry per
/// view and still none keyed on a node. That row is also the probe's positive control: it is what proves the
/// probe can see an entry when there is one.
/// </para>
/// <para>
/// <b>How it looks.</b> By reflection over the live keys of every <c>ConditionalWeakTable</c> field, rather than
/// through a counter in the engine, so the same test runs unchanged against code that has not moved the views.
/// A table that no longer exists holds nothing. Static tables are process-wide and fixtures run in parallel, so
/// only the entries keyed on this test's own nodes are counted.
/// </para>
/// </remarks>
public sealed class NodeViewTableCostTests
{
    private const int Elements = 40;
    private const int Views = 4;

    private static readonly string Html = "<div id=root>"
        + string.Concat(Enumerable.Range(0, Elements).Select(i => $"<p id=p{i} class='a b' title=t>text<i></i></p>"))
        + "</div>";

    /// <summary>
    /// The loop runs inside the script, as the benchmark's does. Each paragraph has two child nodes, one element
    /// child, three attributes and two classes.
    /// </summary>
    private const string ReadEveryView = """
        (() => {
          let total = 0;
          for (const p of document.querySelectorAll('p')) {
            total += p.childNodes.length + p.children.length + p.attributes.length + p.classList.length;
          }
          return total;
        })()
        """;

    private const int ExpectedTotal = Elements * (2 + 1 + 3 + 2);

    private static readonly Type[] ViewClasses =
    [
        typeof(DomChildNodeList), typeof(DomChildHtmlCollection), typeof(DomNamedNodeMap), typeof(DomAttributeTokenList),
        typeof(Node).Assembly.GetType("Jint.HtmlParser.ChildNodeCursor")!,
    ];

    [Test]
    public async Task APageRuntimeKeepsNoTableEntryForTheViewsItsScriptReads()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Html);

        (await page.EvaluateAsync<int>(ReadEveryView)).Should().Be(ExpectedTotal);
        var first = await page.RunOnLoopAsync(engine => Count(engine));
        (await page.EvaluateAsync<int>(ReadEveryView)).Should().Be(ExpectedTotal);
        var second = await page.RunOnLoopAsync(engine => Count(engine));

        using var scope = new AssertionScope();
        first.NodesKeyedInViewTables.Should().Be(0, "the views live on the node, not in a table keyed on it");
        first.ViewsKeyedInWrapperTable.Should().Be(0, "a page runtime keeps a view's wrapper on the view");
        second.Should().Be(first, "a second pass over the same views creates nothing");
    }

    [Test]
    public void StandaloneBindingsKeepTheWrapperTableButNotTheViewTables()
    {
        using var fixture = DomTestFixture.Create(Html);
        fixture.Number(ReadEveryView).Should().Be(ExpectedTotal);
        var first = Count(fixture.Engine, fixture.Document);
        fixture.Number(ReadEveryView).Should().Be(ExpectedTotal);
        var second = Count(fixture.Engine, fixture.Document);

        using var scope = new AssertionScope();
        first.NodesKeyedInViewTables.Should().Be(0, "the views live on the node, not in a table keyed on it");
        first.ViewsKeyedInWrapperTable.Should().Be(Elements * Views,
            "an engine that does not own its nodes keeps each view's wrapper in its own table");
        second.Should().Be(first, "a second pass over the same views creates nothing");
    }

    private readonly record struct Cost(int NodesKeyedInViewTables, int ViewsKeyedInWrapperTable);

    private static Cost Count(Engine engine) => Count(engine, PageRuntime.Find(engine)!.Document!);

    private static Cost Count(Engine engine, Document document)
    {
        var nodes = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var pending = new Stack<Node>();
        pending.Push(document);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            nodes.Add(node);
            for (var child = node.FirstChild; child is not null; child = child.NextSibling) pending.Push(child);
            if (node is Element element)
            {
                for (var i = 0u; i < (uint) element.AttributeCount; i++) nodes.Add(element.GetAttributeAt(i)!);
            }
        }

        var viewTableKeys = ViewClasses.SelectMany(type => LiveKeys(type, null)).Count(nodes.Contains);
        var wrapperKeys = typeof(DomRealm).GetField("_wrappers", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(DomRealm.Of(engine)) is { } wrappers
                ? Keys(wrappers).Count(key => key is DomChildNodeList or DomChildHtmlCollection or DomNamedNodeMap or DomAttributeTokenList)
                : 0;
        return new Cost(viewTableKeys, wrapperKeys);
    }

    /// <summary>The live keys of every <c>ConditionalWeakTable</c> held in a field declared by <paramref name="type"/>.</summary>
    private static IEnumerable<object> LiveKeys(Type type, object? instance)
    {
        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var field in type.GetFields(all))
        {
            if (!field.FieldType.IsGenericType || field.FieldType.GetGenericTypeDefinition() != typeof(ConditionalWeakTable<,>)) continue;
            if (field.GetValue(field.IsStatic ? null : instance) is not { } table) continue;
            foreach (var key in Keys(table)) yield return key;
        }
    }

    private static IEnumerable<object> Keys(object table)
    {
        foreach (var entry in (IEnumerable) table)
        {
            yield return entry.GetType().GetProperty("Key")!.GetValue(entry)!;
        }
    }
}
