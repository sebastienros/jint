#nullable enable
using Jint.HtmlParser;

namespace Jint.Tests.HtmlParser.Html;

/// <summary>
/// <see cref="HtmlFormControlNames"/> answers that no element of a form has a name without looking at the tree, so each
/// change that can give the form a name has to reach it.
/// </summary>
public class FormControlNamesTests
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
                var names = HtmlFormControlNames.For(form, root);
                if (names is null)
                {
                    // Not at once, so that changes also meet a form without values and one built for another tree.
                    if (world.Chance(2)) HtmlFormControlNames.Build(form, root, null, default);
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
        HtmlFormControlNames.Build(form, document, null, default);
        HtmlFormControlNames.For(form, document)!.MayContain("late").Should().BeFalse();

        main.AppendChild(aside);
        HtmlFormState.GetOwner(input).Should().BeSameAs(form);
        HtmlFormControlNames.For(form, document)!.MayContain("late").Should().BeTrue();

        // The form can leave them too, be asked while it is alone, and return.
        main.RemoveChild(form);
        HtmlFormControlNames.Build(form, form, null, default);
        HtmlFormControlNames.For(form, form)!.MayContain("late").Should().BeFalse();
        main.AppendChild(form);
        HtmlFormState.GetOwner(input).Should().BeSameAs(form);
        HtmlFormControlNames.For(form, document).Should().BeNull();
    }

    [Test]
    public void OtherMutationsKeepTheValuesAndAnotherTreeDoesNot()
    {
        var document = Document.CreateHtml();
        var main = document.CreateElement("main");
        document.AppendChild(main);
        var form = document.CreateElement("form");
        main.AppendChild(form);
        HtmlFormControlNames.Build(form, document, null, default);
        var names = HtmlFormControlNames.For(form, document);
        names.Should().NotBeNull();

        for (var i = 0; i < 20; i++)
        {
            var input = document.CreateElement("input");
            form.AppendChild(input);
            input.SetAttribute("class", "x");
            main.AppendChild(document.CreateElement("p"));
        }
        HtmlFormControlNames.For(form, document).Should().BeSameAs(names);

        main.RemoveChild(form);
        HtmlFormControlNames.For(form, form).Should().BeNull();
    }

    [Test]
    public void ValuesOfRenamedControlsDoNotPileUp()
    {
        var document = Document.CreateHtml();
        var form = document.CreateElement("form");
        document.AppendChild(form);
        var input = document.CreateElement("input");
        form.AppendChild(input);
        var builds = 0;
        for (var i = 0; i < 10_000; i++)
        {
            input.SetAttribute("name", "n" + i);
            if (HtmlFormControlNames.For(form, document) is not null) continue;
            HtmlFormControlNames.Build(form, document, null, default);
            builds++;
        }

        builds.Should().BeInRange(100, 200);
    }

    [Test]
    public void AWalkThatIsDisturbedOrEndsEarlyLeavesNoValues()
    {
        var document = Document.CreateHtml();
        var form = document.CreateElement("form");
        document.AppendChild(form);
        for (var i = 0; i < 600; i++) form.AppendChild(document.CreateElement("input"));

        var added = false;
        HtmlFormControlNames.Build(form, document, _ =>
        {
            if (added) return;
            added = true;
            form.InsertBefore(document.CreateElement("input"), form.FirstChild);
        }, default);
        added.Should().BeTrue();
        HtmlFormControlNames.For(form, document).Should().BeNull();

        Assert.Throws<InvalidOperationException>(() =>
            HtmlFormControlNames.Build(form, document, _ => throw new InvalidOperationException(), default));
        form.FormControlNames.Should().BeNull();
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

        internal World(Random random)
        {
            _random = random;
            foreach (var document in new[] { Document.CreateHtml(), Document.CreateHtml() })
            {
                var main = document.CreateElement("main");
                document.AppendChild(main);
                _containers.Add(main);
                _containers.Add(document.CreateDocumentFragment());
                foreach (var name in new[] { "div", "div", "form", "form", "fieldset", "input", "input", "img", "x-field" })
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
            if (element.LocalName is "form" or "div" or "fieldset") _containers.Add(element);
        }

        private T Pick<T>(IReadOnlyList<T> items) => items[_random.Next(items.Count)];
    }
}
