#nullable enable
using System.Globalization;
using Jint.HtmlParser;

namespace Jint.Tests.HtmlParser.LiveTraversal;

public class RangeContentsTests
{
    [TestCase(false)] [TestCase(true)]
    public void CrossBranchContentsPreservePartialClonesAndWholeNodeIdentity(bool extract)
    {
        var doc = Document.CreateXml(); var root = doc.CreateElement("root"); var a = doc.CreateElement("a"); var b = doc.CreateElement("b");
        var textA = doc.CreateTextNode("abcd"); var textB = doc.CreateTextNode("efgh"); var middle = doc.CreateElementNS("urn:x", "x:middle");
        middle.SetAttributeNS("urn:a", "a:key", "v");
        a.AppendChild(textA); b.AppendChild(textB); root.AppendChild(a); root.AppendChild(middle); root.AppendChild(b);
        var range = new DomRange(doc); range.SetStart(new(textA), 2); range.SetEnd(new(textB), 2);
        range.GetText(default).Should().Be("cdef");
        var fragment = extract ? range.ExtractContents() : range.CloneContents();
        fragment.ChildCount.Should().Be(3);
        ((Text) fragment.FirstChild!.FirstChild!).Data.Should().Be("cd");
        ((Text) fragment.LastChild!.FirstChild!).Data.Should().Be("ef");
        fragment.FirstChild.Should().NotBeSameAs(a);
        var copiedMiddle = (Element) fragment.FirstChild.NextSibling!;
        copiedMiddle.NamespaceUri.Should().Be("urn:x"); copiedMiddle.GetAttributeNS("urn:a", "key").Should().Be("v");
        if (extract)
        {
            copiedMiddle.Should().BeSameAs(middle); textA.Data.Should().Be("ab"); textB.Data.Should().Be("gh");
            range.Start.Should().Be(new BoundaryPoint(new(root), 1)); range.Collapsed.Should().BeTrue();
        }
        else { copiedMiddle.Should().NotBeSameAs(middle); range.GetText(default).Should().Be("cdef"); }
    }
    [Test]
    public void SameDataPiAndCdataCopiesUseMutableDataAndDeleteUtf16()
    {
        var doc = Document.CreateXml(); var pi = doc.CreateProcessingInstruction("x", "abc"); pi.Data = "a?>bc";
        var range = new DomRange(doc); range.SetStart(new(pi), 1); range.SetEnd(new(pi), 4);
        ((ProcessingInstruction) range.CloneContents().FirstChild!).Data.Should().Be("?>b"); range.GetText(default).Should().Be("");
        range.DeleteContents(); pi.Data.Should().Be("ac"); range.Collapsed.Should().BeTrue();
        var cdata = doc.CreateCDataSection("a\ud83d\ude00b"); range.SetStart(new(cdata), 2); range.SetEnd(new(cdata), 3);
        range.GetText(default).Should().Be("\ude00"); ((CDataSection) range.ExtractContents().FirstChild!).Data.Should().Be("\ude00");
    }
    [Test]
    public void InsertPrevalidatesBeforeSplitAndCollapsedInsertionExpandsRange()
    {
        var doc = Document.CreateHtml(); var root = doc.CreateElement("div"); var text = doc.CreateTextNode("abcd"); root.AppendChild(text);
        var range = new DomRange(doc); range.SetStart(new(text), 2); range.Collapse(true);
        Assert.Throws<DomException>(() => range.InsertNode(new(root)))!.Name.Should().Be("HierarchyRequestError");
        text.Data.Should().Be("abcd"); root.ChildCount.Should().Be(1);
        var inserted = doc.CreateElement("b"); range.InsertNode(new(inserted)); root.ChildCount.Should().Be(3);
        range.Start.Should().Be(new BoundaryPoint(new(text), 2)); range.End.Should().Be(new BoundaryPoint(new(root), 2));
        ((Text) root.LastChild!).Data.Should().Be("cd");
    }
    [Test]
    public void DoctypeCopyFailsBeforeMutationButDeleteRemovesIt()
    {
        var doc = Document.CreateXml(); var type = doc.CreateDocumentType("root"); var root = doc.CreateElement("root"); doc.AppendChild(type); doc.AppendChild(root);
        var range = new DomRange(doc); range.SelectNode(new(type));
        Assert.Throws<DomException>(() => range.ExtractContents())!.Name.Should().Be("HierarchyRequestError");
        Assert.Throws<DomException>(() => range.CloneContents())!.Name.Should().Be("HierarchyRequestError");
        range.Collapsed.Should().BeFalse(); type.ParentNode.Should().BeSameAs(doc);
        range.DeleteContents(); type.ParentNode.Should().BeNull(); range.Collapsed.Should().BeTrue();
    }
    [Test]
    public void SurroundRefusesPartialNonTextBeforeParentTypeAndUsesTheActualRange()
    {
        var doc = Document.CreateHtml(); var root = doc.CreateElement("div"); var a = doc.CreateElement("a"); var text = doc.CreateTextNode("abcd"); a.AppendChild(text); root.AppendChild(a);
        var range = new DomRange(doc); range.SetStart(new(text), 1); range.SetEnd(new(root), 1);
        Assert.Throws<DomException>(() => range.SurroundContents(new(doc)))!.Name.Should().Be("InvalidStateError");
        range.SetEnd(new(text), 3); var wrapper = doc.CreateElement("b"); range.SurroundContents(new(wrapper));
        ((Text) wrapper.FirstChild!).Data.Should().Be("bc"); range.Start.Container.Node.Should().BeSameAs(a); range.End.Offset.Should().Be(range.Start.Offset + 1);
    }
    [Test]
    public void GetTextUsesContainerGapsAndExcludesUnselectedSiblingText()
    {
        var doc = Document.CreateHtml(); var root = doc.CreateElement("div"); root.AppendChild(doc.CreateTextNode("a")); root.AppendChild(doc.CreateTextNode("b")); root.AppendChild(doc.CreateTextNode("c"));
        var range = new DomRange(doc); range.SetStart(new(root), 1); range.SetEnd(new(root), 2); range.GetText(default).Should().Be("b");
        range.SetStart(new(root.FirstChild!), 1); range.SetEnd(new(root.LastChild!), 0); range.GetText(default).Should().Be("b");
    }
    [Test]
    public void FullTemplateCloneCopiesHostedContentsButPartialOrdinaryCopyDoesNot()
    {
        var doc = Document.CreateHtml(); var parent = doc.CreateElement("div"); var template = doc.CreateElement("template");
        template.TemplateContent!.AppendChild(template.TemplateContent.OwnerDocument!.CreateTextNode("hosted"));
        var ordinary = doc.CreateTextNode("light"); template.AppendChild(ordinary); parent.AppendChild(template);
        var range = new DomRange(doc); range.SelectNode(new(template));
        var full = (Element) range.CloneContents().FirstChild!;
        ((Text) full.TemplateContent!.FirstChild!).Data.Should().Be("hosted"); full.TemplateContent.FirstChild.Should().NotBeSameAs(template.TemplateContent.FirstChild);
        range.SetStart(new(ordinary), 2); range.SetEnd(new(parent), 1);
        var partial = (Element) range.CloneContents().FirstChild!;
        partial.TemplateContent!.ChildCount.Should().Be(0); ((Text) partial.FirstChild!).Data.Should().Be("ght");
    }
    [Test]
    public void DeepPartialCloneAndExtractUseFrames()
    {
        var doc = Document.CreateHtml(); var root = doc.CreateElement("div"); var branch = doc.CreateElement("b"); root.AppendChild(branch);
        var node = branch;
        for (var i = 0; i < 3000; i++) { var child = doc.CreateElement("i"); node.AppendParsedChild(child); node = child; }
        var text = doc.CreateTextNode("abcd"); node.AppendParsedChild(text);
        var range = new DomRange(doc); range.SetStart(new(text), 2); range.SetEnd(new(root), 1);
        range.CloneContents().ChildCount.Should().Be(1);
        range.ExtractContents().ChildCount.Should().Be(1); text.Data.Should().Be("ab"); range.Collapsed.Should().BeTrue();
    }

    // DOM §5.5: every level is copied once. The count is of nodes looked at for options, so it says what the
    // copy costs on any machine: twice the depth is twice the work.
    [TestCase(false)]
    [TestCase(true)]
    public void CopyLooksAtEveryPartlySelectedLevelOnce(bool extract)
    {
        var shallow = SelectWorkOfCopy(500, extract);
        var deep = SelectWorkOfCopy(1000, extract);
        deep.Should().BeLessThan(3 * shallow + 100);
    }

    // Nobody can observe the copies yet, so none of their ancestors is asked for observers.
    [Test]
    public void CloneAsksNoAncestorOfACopyForObservers()
    {
        var (document, range) = DeepBranches(500);
        using var subscription = document.ObserveMutations(document.CreateElement("p"), new MutationObserverOptions { ChildList = true });
        var visits = 0;
        document.MutationAncestorVisited = () => visits++;
        range.CloneContents();
        visits.Should().BeLessThan(10);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CopyKeepsTheOrderOfPartlyAndFullySelectedNodes(bool extract)
    {
        var (_, range) = DeepBranches(2);
        MarkupSerializer.ToHtmlChildren(CopyOf(range, extract)).Should().Be(
            "<div><div><div>ft</div><p id=\"1\"></p></div><p id=\"0\"></p></div>" +
            "<div><p id=\"0\"></p><div><p id=\"1\"></p><div>ri</div></div></div>");
    }

    // The last option is copied after the ones before it left the source, where it is then the only one to select.
    [TestCase(false, 2)]
    [TestCase(true, 3)]
    public void PartlyCopiedSelectHasTheOptionSelectedWhenItWasCopied(bool extract, int selected)
    {
        var document = Document.CreateHtml();
        var root = document.CreateElement("div");
        root.AppendChild(document.CreateTextNode("before"));
        var select = document.CreateElement("select"); root.AppendChild(select);
        var options = new Element[4];
        for (var i = 0; i < options.Length; i++)
        {
            options[i] = document.CreateElement("option");
            options[i].AppendChild(document.CreateTextNode("option"));
            select.AppendChild(options[i]);
        }
        options[2].GetHtmlState()!.Option!.SetSelected(true, default);
        var range = new DomRange(document);
        range.SetStart(new(root.FirstChild!), 3); range.SetEnd(new(options[3].FirstChild!), 2);

        var copied = (Element) CopyOf(range, extract).LastChild!;

        MarkupSerializer.ToHtmlChildren(copied).Should().Be(
            "<option>option</option><option>option</option><option>option</option><option>op</option>");
        copied.GetHtmlState()!.Select!.GetSelectedIndex(default).Should().Be(selected);
    }

    private static long SelectWorkOfCopy(int depth, bool extract)
    {
        // Moving a paragraph with contents looks at its new ancestors, copying one does not.
        var (document, range) = DeepBranches(depth, filled: !extract);
        var probe = new HtmlSelectWorkProbe(); document.SelectWorkProbe = probe;
        CopyOf(range, extract);
        return probe.Units;
    }

    private static DocumentFragment CopyOf(DomRange range, bool extract) => extract ? range.ExtractContents() : range.CloneContents();

    /// <summary>Two branches with one selected paragraph per level, and a range from the text at the bottom of the first to that of the second.</summary>
    private static (Document Document, DomRange Range) DeepBranches(int depth, bool filled = false)
    {
        var document = Document.CreateHtml();
        var root = document.CreateElement("div");
        var ends = new Text[2];
        for (var side = 0; side < 2; side++)
        {
            var node = root;
            for (var level = -1; level < depth; level++)
            {
                var child = document.CreateElement("div");
                var paragraph = document.CreateElement("p"); paragraph.SetAttribute("id", level.ToString(CultureInfo.InvariantCulture));
                if (level >= 0 && side == 1) node.AppendParsedChild(paragraph);
                node.AppendParsedChild(child);
                if (level >= 0 && side == 0) node.AppendParsedChild(paragraph);
                if (filled) paragraph.AppendParsedChild(document.CreateTextNode("text"));
                node = child;
            }
            ends[side] = document.CreateTextNode(side == 0 ? "left" : "right");
            node.AppendParsedChild(ends[side]);
        }
        var range = new DomRange(document);
        range.SetStart(new(ends[0]), 2); range.SetEnd(new(ends[1]), 2);
        return (document, range);
    }
}
