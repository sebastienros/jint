#nullable enable
using Jint.HtmlParser;

namespace Jint.Tests.HtmlParser.Html;

/// <summary>
/// <see cref="HtmlSupportedNames"/> answers that no element gives a form or a document a name without looking at the tree,
/// so each change that can give it one has to reach it.
/// </summary>
public class SupportedNamesTests
{
    private static readonly string[] Values = ["a", "b", "c", "target", "other"];

    /// <summary>
    /// Random changes, each followed by a comparison with a walk: whatever the walk finds, the set has to know.
    /// </summary>
    [Test]
    public void NoSequenceOfChangesHidesAnOwnedName([Range(0, 39)] int seed)
    {
        var world = new World(new Random(seed));
        var absent = 0;
        for (var step = 0; step < 600; step++)
        {
            var change = world.Change();
            foreach (var form in world.Forms)
            {
                var root = HtmlFormAssociation.OrdinaryRoot(form);
                var names = HtmlSupportedNames.For(form, root);
                if (names is null)
                {
                    // Not at once, so that changes also meet a form without values and one built for another tree.
                    if (world.Chance(2)) HtmlSupportedNames.Build(form, root, null, default);
                    continue;
                }

                foreach (var value in Values)
                {
                    if (names.MayContain(value)) continue;
                    absent++;
                    Owned(form, root).Any(e => e.GetAttribute("id") == value || e.GetAttribute("name") == value)
                        .Should().BeFalse($"seed {seed}, step {step}: '{value}' was called absent after: {change}");
                }
            }
        }

        absent.Should().BeGreaterThan(100, "a set that contains everything would pass too");
    }

    /// <summary>
    /// The same for the documents. Their names come from other elements, and an <c>id</c> counts only for some. A host also
    /// keeps the answer that a name is absent, until the document signals. When the document says that it knows the only
    /// element of a name, the walk has to find that one and no other.
    /// </summary>
    [Test]
    public void NoSequenceOfChangesHidesANameOfADocument([Range(0, 39)] int seed)
    {
        var world = new World(new Random(seed));
        var absent = 0;
        var alone = 0;
        var kept = world.Documents.ToDictionary(document => document, _ => new HashSet<string>());
        foreach (var (document, answers) in kept) document.NameSignal = answers.Clear;
        for (var step = 0; step < 600; step++)
        {
            var change = world.Change();
            foreach (var document in world.Documents)
            {
                foreach (var value in kept[document])
                {
                    NodeTraversal.DescendantElements(document, default).Any(e => GivesDocument(e, value))
                        .Should().BeFalse($"seed {seed}, step {step}: '{value}' came without a signal after: {change}");
                }

                var names = HtmlSupportedNames.For(document);
                if (names is null)
                {
                    if (world.Chance(2)) HtmlSupportedNames.Build(document, null, default);
                    continue;
                }

                foreach (var value in Values)
                {
                    var givers = NodeTraversal.DescendantElements(document, default).Where(e => GivesDocument(e, value)).ToList();
                    var given = givers.Count > 0;
                    if (names.TryFindOnly(document, value, out var only))
                    {
                        givers.Should().BeEquivalentTo(only is null ? [] : new[] { only }, options => options.ComparingByValue<Element>(),
                            $"seed {seed}, step {step}: '{value}' was called known after: {change}");
                        if (given) alone++;
                    }

                    // A value that stayed when its element left is absent as well.
                    if (!given) kept[document].Add(value);
                    if (names.MayContain(value)) continue;
                    absent++;
                    given.Should().BeFalse($"seed {seed}, step {step}: '{value}' was called absent after: {change}");
                }
            }
        }

        absent.Should().BeGreaterThan(100, "a set that contains everything would pass too");
        alone.Should().BeGreaterThan(5, "a document that never knows the only element would pass too");
    }

    /// <summary>
    /// A page that puts a new form in the place of the old one gives the new one its name before the old one is gone. The name
    /// still belongs to one element at a time, so no read of it owes a walk.
    /// </summary>
    [Test]
    public void AnElementThatIsReplacedLeavesItsNameToOneElement()
    {
        var document = Document.CreateHtml();
        var main = document.CreateElement("main");
        document.AppendChild(main);
        HtmlSupportedNames.Build(document, null, default);
        Element? before = null;
        for (var i = 0; i < 3; i++)
        {
            var form = document.CreateElement("form");
            form.SetAttribute("id", "f");
            form.SetAttribute("name", "f");
            Only(document).Should().BeSameAs(before, "a form outside the document gives it nothing");
            if (before is null) main.AppendChild(form);
            else main.ReplaceChild(form, before);
            main.AppendChild(document.CreateElement("p"));
            Only(document).Should().BeSameAs(form);
            before = form;
        }

        var second = document.CreateElement("img");
        second.SetAttribute("name", "f");
        main.AppendChild(second);
        HtmlSupportedNames.For(document)!.TryFindOnly(document, "f", out _).Should().BeFalse("two elements have the name");

        static Element? Only(Document document)
        {
            HtmlSupportedNames.For(document)!.TryFindOnly(document, "f", out var only).Should().BeTrue();
            return only;
        }
    }

    // https://html.spec.whatwg.org/multipage/dom.html#dom-document-nameditem-filter, in other words than the implementation.
    private static bool GivesDocument(Element element, string value)
        => element.NamespaceUri == Namespaces.Html && element.LocalName switch
        {
            "embed" or "form" or "iframe" => element.GetAttribute("name") == value,
            "img" => element.GetAttribute("name") == value || element.GetAttribute("id") == value && element.GetAttribute("name") is { Length: > 0 },
            "object" => element.GetAttribute("name") == value || element.GetAttribute("id") == value,
            _ => false,
        };

    /// <summary>The set of a document says more than that a value may be there: it leaves out what never gives a name.</summary>
    [TestCase("form", null, "x", "x")]
    [TestCase("form", "i", null, "")]
    [TestCase("form", "i", "x", "x")]
    [TestCase("embed", "i", "x", "x")]
    [TestCase("iframe", "i", "x", "x")]
    [TestCase("frame", "i", "x", "x")]
    [TestCase("img", "i", null, "")]
    [TestCase("img", "i", "", "")]
    [TestCase("img", "i", "x", "i,x")]
    [TestCase("object", "i", null, "i")]
    [TestCase("object", "i", "x", "i,x")]
    [TestCase("object", "", "", "")]
    [TestCase("input", "i", "x", "")]
    [TestCase("div", "i", "x", "")]
    public void ADocumentKnowsTheNamesThatAnElementGivesIt(string kind, string? id, string? name, string expected)
    {
        // Built before the attributes, before the element enters the tree, and after that.
        for (var built = 0; built < 3; built++)
        {
            var document = Document.CreateHtml();
            var main = document.CreateElement("main");
            document.AppendChild(main);
            var element = document.CreateElement(kind);
            if (built == 0) HtmlSupportedNames.Build(document, null, default);
            if (id is not null) element.SetAttribute("id", id);
            if (name is not null) element.SetAttribute("name", name);
            if (built == 1) HtmlSupportedNames.Build(document, null, default);
            main.AppendParsedChild(element);
            if (built == 2) HtmlSupportedNames.Build(document, null, default);

            var names = HtmlSupportedNames.For(document)!;
            string.Join(",", new[] { "", "i", "x" }.Where(names.MayContain)).Should().Be(expected);
        }
    }

    /// <summary>
    /// Markup such as <c>table > form</c> leaves the controls outside the form that the parser gave them. When the form
    /// moves away they keep it as their owner, so they can come back into its tree without a change of owner.
    /// </summary>
    [Test]
    public void AControlOutsideItsFormIsKnownWhenItEntersTheTreeOfTheForm()
    {
        var document = Document.CreateHtml();
        var main = document.CreateElement("main");
        document.AppendChild(main);
        var aside = document.CreateElement("div");
        var form = document.CreateElement("form");
        aside.AppendChild(form);
        var input = document.CreateElement("input");
        input.SetAttribute("name", "late");
        HtmlFormAssociation.AssociateFromParser(input, form);
        aside.AppendParsedChild(input);

        main.AppendChild(form);
        HtmlFormState.GetOwner(input).Should().BeSameAs(form);
        HtmlSupportedNames.Build(form, document, null, default);
        HtmlSupportedNames.For(form, document)!.MayContain("late").Should().BeFalse();

        main.AppendChild(aside);
        HtmlFormState.GetOwner(input).Should().BeSameAs(form);
        HtmlSupportedNames.For(form, document)!.MayContain("late").Should().BeTrue();

        // The form can leave them too, be asked while it is alone, and return.
        main.RemoveChild(form);
        HtmlSupportedNames.Build(form, form, null, default);
        HtmlSupportedNames.For(form, form)!.MayContain("late").Should().BeFalse();
        main.AppendChild(form);
        HtmlFormState.GetOwner(input).Should().BeSameAs(form);
        HtmlSupportedNames.For(form, document).Should().BeNull();
    }

    [Test]
    public void OtherMutationsKeepTheValuesAndAnotherTreeDoesNot()
    {
        var document = Document.CreateHtml();
        var main = document.CreateElement("main");
        document.AppendChild(main);
        var form = document.CreateElement("form");
        main.AppendChild(form);
        HtmlSupportedNames.Build(form, document, null, default);
        var names = HtmlSupportedNames.For(form, document);
        names.Should().NotBeNull();

        for (var i = 0; i < 20; i++)
        {
            var input = document.CreateElement("input");
            form.AppendChild(input);
            input.SetAttribute("class", "x");
            main.AppendChild(document.CreateElement("p"));
        }
        HtmlSupportedNames.For(form, document).Should().BeSameAs(names);

        main.RemoveChild(form);
        HtmlSupportedNames.For(form, form).Should().BeNull();
    }

    /// <summary>
    /// The values of an element that is renamed again and again are let go, so that they do not pile up. Each time costs a walk
    /// of the tree, and in a large tree that has to happen less often.
    /// </summary>
    [Test]
    public void ValuesOfARenamedElementDoNotPileUp([Values] bool ofDocument, [Values(0, 8_000)] int others)
    {
        var document = Document.CreateHtml();
        var main = document.CreateElement("main");
        document.AppendChild(main);
        for (var i = 0; i < others; i++) main.AppendChild(document.CreateElement("p"));
        var form = document.CreateElement("form");
        main.AppendChild(form);
        var renamed = document.CreateElement(ofDocument ? "img" : "input");
        form.AppendChild(renamed);
        var walks = 0;
        for (var i = 0; i < 10_000; i++)
        {
            renamed.SetAttribute("name", "n" + i);
            if ((ofDocument ? HtmlSupportedNames.For(document) : HtmlSupportedNames.For(form, document)) is not null) continue;
            if (ofDocument) HtmlSupportedNames.Build(document, null, default);
            else HtmlSupportedNames.Build(form, document, null, default);
            walks++;
        }

        if (others == 0) walks.Should().BeInRange(100, 200);
        else walks.Should().BeInRange(5, 1 + 10_000 * 8 / others, "after the first walk, a name pays for at most eight elements");
    }

    [Test]
    public void AWalkThatIsDisturbedOrEndsEarlyLeavesNoValues()
    {
        var document = Document.CreateHtml();
        var form = document.CreateElement("form");
        document.AppendChild(form);
        for (var i = 0; i < 600; i++) form.AppendChild(document.CreateElement("input"));

        var added = false;
        HtmlSupportedNames.Build(form, document, _ =>
        {
            if (added) return;
            added = true;
            form.InsertBefore(document.CreateElement("input"), form.FirstChild);
        }, default);
        added.Should().BeTrue();
        HtmlSupportedNames.For(form, document).Should().BeNull();

        Assert.Throws<InvalidOperationException>(() =>
            HtmlSupportedNames.Build(form, document, _ => throw new InvalidOperationException(), default));
        form.SupportedNames.Should().BeNull();
    }

    /// <summary>An answer that a host kept from a disturbed walk ends like any other, and so does one from before a walk that failed.</summary>
    [Test]
    public void AWalkThatIsDisturbedOrEndsEarlyStillLeadsToASignal()
    {
        var document = Document.CreateHtml();
        var main = document.CreateElement("main");
        document.AppendChild(main);
        for (var i = 0; i < 600; i++) main.AppendChild(document.CreateElement("p"));
        var form = document.CreateElement("form");
        form.SetAttribute("name", "late");
        var signals = 0;
        document.NameSignal = () => signals++;

        var added = false;
        HtmlSupportedNames.Build(document, _ =>
        {
            if (added) return;
            added = true;
            main.AppendChild(document.CreateElement("p"));
        }, default);
        added.Should().BeTrue();
        HtmlSupportedNames.For(document).Should().BeNull();
        signals.Should().Be(0);
        main.AppendChild(form);
        signals.Should().Be(1);

        Assert.Throws<InvalidOperationException>(() =>
            HtmlSupportedNames.Build(document, _ => throw new InvalidOperationException(), default));
        document.SupportedNames.Should().BeNull();
        signals.Should().Be(2);
    }

    private static IEnumerable<Element> Owned(Element form, Node root)
        => (root is Element element ? [element] : Array.Empty<Element>())
            .Concat(NodeTraversal.DescendantElements(root, default))
            .Where(e => ReferenceEquals(HtmlFormState.GetOwner(e), form));

    private sealed class World
    {
        private readonly Random _random;
        private readonly List<Element> _nodes = [];
        private readonly List<Node> _containers = [];
        internal List<Element> Forms { get; } = [];
        internal List<Document> Documents { get; } = [];

        internal World(Random random)
        {
            _random = random;
            foreach (var document in new[] { Document.CreateHtml(), Document.CreateHtml() })
            {
                Documents.Add(document);
                var main = document.CreateElement("main");
                document.AppendChild(main);
                _containers.Add(main);
                _containers.Add(document.CreateDocumentFragment());
                foreach (var name in new[] { "div", "div", "form", "form", "fieldset", "input", "input", "img", "x-field", "object", "embed", "iframe" })
                {
                    Track(document.CreateElement(name));
                }
                var host = document.CreateElement("div");
                main.AppendChild(host);
                _containers.Add(ShadowTree.Attach(host, new ShadowRootInit(ShadowRootMode.Open), default));
            }
            Forms[0].SetAttribute("id", "target");
            Forms[1].SetAttribute("id", "other");
        }

        internal bool Chance(int of) => _random.Next(of) == 0;

        internal string Change()
        {
            var node = Pick(_nodes);
            switch (_random.Next(12))
            {
                case 0 or 1 or 2:
                    var target = Pick(_containers);
                    for (Node? ancestor = target; ancestor is not null; ancestor = ancestor.ParentNode)
                    {
                        if (ReferenceEquals(ancestor, node)) return "nothing";
                    }
                    if (Chance(2)) target.AppendChild(node); else target.InsertBefore(node, target.FirstChild);
                    return "move of " + node.LocalName;
                case 3:
                    node.ParentNode?.RemoveChild(node);
                    return "removal of " + node.LocalName;
                case 4 or 5:
                    var name = Chance(2) ? "id" : "name";
                    node.SetAttribute(name, Pick(Values));
                    return "write of " + name;
                case 6:
                    if (node.GetAttributeNode("name") is { } existing) existing.Value = Pick(Values);
                    var attribute = node.OwnerDocument!.CreateAttribute(Chance(2) ? "id" : "name");
                    attribute.Value = Pick(Values);
                    node.SetAttributeNode(attribute);
                    return "attribute node";
                case 7:
                    if (Chance(3)) node.RemoveAttribute("form"); else node.SetAttribute("form", Pick(Values));
                    return "form reference";
                case 8:
                    node.RemoveAttribute(Chance(2) ? "id" : "name");
                    return "removal of a name";
                case 9:
                    var custom = Pick(_nodes.Where(e => e.LocalName == "x-field").ToList());
                    var enable = !HtmlFormState.IsFormAssociated(custom);
                    HtmlFormState.SetFormAssociatedCustomElement(custom, enable);
                    if (enable) HtmlFormState.ResetOwner(custom);
                    return "category of a custom element";
                case 10:
                    var form = Pick(Forms);
                    var root = HtmlFormAssociation.OrdinaryRoot(form);
                    var places = _containers.Where(c => ReferenceEquals(HtmlFormAssociation.OrdinaryRoot(c), root)).ToList();
                    if (places.Count == 0 || _nodes.Count > 60) return "nothing";
                    var parsed = form.OwnerDocument!.CreateElement("input");
                    parsed.SetAttribute("name", Pick(Values));
                    HtmlFormAssociation.AssociateFromParser(parsed, form);
                    Pick(places).AppendParsedChild(parsed);
                    Track(parsed);
                    return "control from the parser";
                default:
                    if (_nodes.Count > 60) return "nothing";
                    var copy = (Element) node.CloneNode(deep: true);
                    Track(copy);
                    foreach (var element in NodeTraversal.DescendantElements(copy, default)) Track(element);
                    return "clone";
            }
        }

        private void Track(Element element)
        {
            _nodes.Add(element);
            if (element.LocalName == "form") Forms.Add(element);
            if (element.LocalName is "form" or "div" or "fieldset" or "object") _containers.Add(element);
        }

        private T Pick<T>(IReadOnlyList<T> items) => items[_random.Next(items.Count)];
    }
}
