using System.Text;
using AwesomeAssertions.Execution;
using Jint.Browser.Accessibility;
using Jint.Browser.Dom;
using Jint.HtmlParser;

namespace Jint.Tests.Browser.Accessibility;

/// <summary>
/// Regression and scaling tests verifying linear-time <see cref="AccessibilityTree"/>,
/// <see cref="AccessibleName"/>, and <see cref="HtmlLabelAssociation"/> behaviour over large forms,
/// ARIA reference tables, and deep <c>inert</c> / <c>contenteditable</c> subtrees, plus mutation-stamp
/// cache invalidation.
/// </summary>
public sealed class AccessibilityScalingTests
{
    /// <summary>
    /// https://w3c.github.io/accname/#comp_host_language_label — large forms mixing <c>&lt;label for&gt;</c>
    /// and ancestor <c>&lt;label&gt;</c> associations resolve accessible names, suppress duplicate label text,
    /// and answer role queries accurately via the single-pass <c>LabelIndex</c>.
    /// </summary>
    [Test]
    public void LargeFormWithExplicitAndWrappingLabelsResolvesAllNamesAndSuppressesLabelText()
    {
        const int halfCount = 500;
        var html = new StringBuilder();
        html.Append("<!doctype html><html><head><title>Large Form</title></head><body><form>");
        for (var i = 0; i < halfCount; i++)
        {
            html.Append($"<div class='row'><label for='field-{i}'>Explicit {i}</label><input id='field-{i}' type='text' value='v{i}'></div>");
        }

        for (var i = 0; i < halfCount; i++)
        {
            html.Append($"<div class='row'><label>Wrapped {i} <input id='wrap-{i}' type='checkbox'></label></div>");
        }

        html.Append("<label for='missing'>Unassociated Label</label>");
        html.Append("</form></body></html>");

        var document = PageFixture.Parse(html.ToString());
        document.MayHaveLabelElement.Should().BeTrue();

        var tree = AccessibilityTree.Build(document, AccessibilityOptions.Snapshot);
        var snapshot = AccessibilitySnapshot.Render(tree);

        snapshot.Should().Contain("- textbox \"Explicit 0\"");
        snapshot.Should().Contain($"- textbox \"Explicit {halfCount - 1}\"");
        snapshot.Should().Contain("- checkbox \"Wrapped 0\"");
        snapshot.Should().Contain($"- checkbox \"Wrapped {halfCount - 1}\"");
        // Labels associated with a control suppress their own StaticText so names are not emitted twice,
        // whereas an unassociated <label> retains its StaticText.
        snapshot.Should().NotContain("- text: Explicit 0");
        snapshot.Should().NotContain("- text: Wrapped 0");
        snapshot.Should().Contain("- text: Unassociated Label");

        var matches = new List<Element>();
        AccessibilityTree.Query(
            document,
            [document],
            new AxRoleQuery { Role = "textbox", Name = $"Explicit {halfCount - 1}", NameExact = true },
            matches);
        matches.Should().ContainSingle().Which.GetAttribute("id").Should().Be($"field-{halfCount - 1}");
    }

    /// <summary>
    /// https://w3c.github.io/accname/#comp_labelledby — <c>aria-labelledby</c> and <c>aria-describedby</c>
    /// resolve target elements in O(1) per ID through <see cref="ContentDom.ElementById"/>.
    /// </summary>
    [Test]
    public void LargeAriaReferenceTableResolvesNamesAndDescriptionsAccurately()
    {
        const int rowCount = 500;
        var html = new StringBuilder();
        html.Append("<!doctype html><html><body><table>");
        for (var i = 0; i < rowCount; i++)
        {
            html.Append(
                $"<tr>" +
                $"<td><span id='lbl-{i}'>Row {i}</span><span id='desc-{i}'>Detail {i}</span></td>" +
                $"<td><button id='btn-{i}' aria-labelledby='lbl-{i}' aria-describedby='desc-{i}'>Act</button></td>" +
                $"</tr>");
        }

        html.Append("</table></body></html>");

        var document = PageFixture.Parse(html.ToString());
        document.MayHaveLabelElement.Should().BeFalse();

        var root = AccessibilityTree.Build(document, AccessibilityOptions.Default);
        var buttons = new List<AxNode>();
        CollectByRole(root, "button", buttons);

        buttons.Count.Should().Be(rowCount);
        buttons[0].Name.Should().Be("Row 0");
        buttons[0].Description.Should().Be("Detail 0");
        buttons[rowCount - 1].Name.Should().Be($"Row {rowCount - 1}");
        buttons[rowCount - 1].Description.Should().Be($"Detail {rowCount - 1}");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#the-inert-attribute and
    /// https://html.spec.whatwg.org/multipage/interaction.html#editing-host — top-down propagation of
    /// <c>inert</c> and <c>contenteditable</c> across HTML and embedded SVG subtrees matches full and
    /// partial tree builds at deep nesting levels.
    /// </summary>
    [Test]
    public void DeepInertAndContentEditableSubtreesPropagateFocusabilityInFullAndPartialBuilds()
    {
        const int depth = 400;
        var html = new StringBuilder();
        html.Append("<!doctype html><html><body>");

        // Branch 1: deep contenteditable="true" -> contenteditable="false" -> contenteditable="plaintext-only",
        // plus an SVG wrapper inheriting editing to an inner HTML foreignObject leaf.
        html.Append("<div contenteditable='true'>");
        for (var i = 0; i < depth; i++)
        {
            html.Append("<div>");
        }

        html.Append("<section id='edit-true' role='region' aria-label='Editable Region'>");
        html.Append("<div contenteditable='false'><article id='edit-false' role='article' aria-label='NonEditable Article'>");
        html.Append("<div contenteditable='plaintext-only'>");
        html.Append("<aside id='edit-plain' role='complementary' aria-label='Plaintext Aside'></aside>");
        html.Append("<svg><foreignObject><aside id='edit-foreign' role='complementary' aria-label='Foreign Aside'></aside></foreignObject></svg>");
        html.Append("</div>");
        html.Append("</article></div></section>");

        for (var i = 0; i < depth; i++)
        {
            html.Append("</div>");
        }

        html.Append("</div>");

        // Branch 2: deep inert ancestor suppressing focusability even on a button and tabindex="0" descendant.
        html.Append("<div inert>");
        for (var i = 0; i < depth; i++)
        {
            html.Append("<div>");
        }

        html.Append("<button id='inert-btn'>Inert Action</button>");
        for (var i = 0; i < depth; i++)
        {
            html.Append("</div>");
        }

        html.Append("</div></body></html>");

        var document = PageFixture.Parse(html.ToString());
        var fullTree = AccessibilityTree.Build(document, AccessibilityOptions.Default);

        IsFocusable(FindByElementId(fullTree, "edit-true")!).Should().BeTrue();
        IsFocusable(FindByElementId(fullTree, "edit-false")!).Should().BeFalse();
        IsFocusable(FindByElementId(fullTree, "edit-plain")!).Should().BeTrue();
        IsFocusable(FindByElementId(fullTree, "edit-foreign")!).Should().BeFalse();
        IsFocusable(FindByElementId(fullTree, "inert-btn")!).Should().BeFalse();

        // Partial tree builds rooted inside deep ancestors must produce identical focusability properties.
        IsFocusable(AccessibilityTree.Build(ContentDom.ElementById(document, "edit-true")!)!).Should().BeTrue();
        IsFocusable(AccessibilityTree.Build(ContentDom.ElementById(document, "edit-false")!)!).Should().BeFalse();
        IsFocusable(AccessibilityTree.Build(ContentDom.ElementById(document, "edit-plain")!)!).Should().BeTrue();
        IsFocusable(AccessibilityTree.Build(ContentDom.ElementById(document, "edit-foreign")!)!).Should().BeFalse();
        IsFocusable(AccessibilityTree.Build(ContentDom.ElementById(document, "inert-btn")!)!).Should().BeFalse();
    }

    /// <summary>What holds a document of its own is focusable without a <c>tabindex</c>.</summary>
    [TestCase("<iframe id=f></iframe>")]
    [TestCase("<frameset><frame id=f></frameset>")]
    public void AFrameIsFocusable(string markup)
    {
        IsFocusable(AccessibilityTree.Build(ContentDom.ElementById(PageFixture.Parse(markup), "f")!)!).Should().BeTrue();
    }

    /// <summary>
    /// Verifies that <see cref="AccessibleName"/> invalidates its cached <c>LabelIndex</c> whenever the
    /// document's mutation stamp advances, and that <c>HTMLInputElement.labels</c> short-circuits cleanly
    /// when a document has never created a <c>&lt;label&gt;</c> element.
    /// </summary>
    [Test]
    public async Task LabelIndexInvalidatesOnDomMutationAndFastExitsWithoutLabels()
    {
        var document = PageFixture.Parse("<!doctype html><html><body><label id='l' for='a'>Alpha</label><input id='a'><input id='b'></body></html>");
        var names = new AccessibleName(new ElementVisibility(useComputedStyle: false));
        var inputA = ContentDom.ElementById(document, "a")!;
        var inputB = ContentDom.ElementById(document, "b")!;
        var label = ContentDom.ElementById(document, "l")!;

        names.Compute(inputA, "textbox").Should().Be("Alpha");
        names.Compute(inputB, "textbox").Should().BeEmpty();
        names.LabelsAControl(label).Should().BeTrue();

        // Retarget the <label>'s `for` attribute on the same AccessibleName instance.
        label.SetAttribute("for", "b");
        names.Compute(inputA, "textbox").Should().BeEmpty();
        names.Compute(inputB, "textbox").Should().Be("Alpha");

        label.SetAttribute("for", "missing");
        names.LabelsAControl(label).Should().BeFalse();

        // Document without any <label> element exercises the MayHaveLabelElement == false fast exit in script,
        // and dynamically creating one enables live label association immediately.
        await using var browser = new Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><input id='x'>");
        var counts = await page.EvaluateAsync<string>("""
            (() => {
                const input = document.getElementById('x');
                const before = input.labels.length;
                const lbl = document.createElement('label');
                lbl.htmlFor = 'x';
                lbl.textContent = 'Dynamic';
                document.body.appendChild(lbl);
                const after = input.labels.length;
                return `${before}|${after}`;
            })()
            """);

        counts.Should().Be("0|1");
    }

    /// <summary>
    /// Verifies that the UA-only visibility fast path and cached <see cref="Jint.Browser.Dom.Views.CssCascade.Traversal"/>
    /// reuse match full CSS cascade semantics across inline <c>visibility: hidden</c> / <c>visibility: visible</c>,
    /// dynamic author <c>&lt;style&gt;</c> overrides of <c>[hidden]</c>, closed/open <c>&lt;dialog&gt;</c>, and popovers.
    /// </summary>
    [Test]
    public async Task VisibilityFastPathRespectsInlineStylesAuthorRulesDialogsAndPopovers()
    {
        await using var browser = new Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <!doctype html>
            <html>
              <body>
                <button id="plain" type="button">Plain</button>
                <button id="hidden-attr" type="button" hidden>HiddenAttr</button>
                <dialog id="dlg"><button type="button">DialogBtn</button></dialog>
                <div id="pop" popover><button type="button">PopoverBtn</button></div>
                <div style="visibility: hidden">
                  <button id="vis-hidden" type="button">HiddenVis</button>
                  <button id="vis-shown" type="button" style="visibility: visible">VisibleChild</button>
                </div>
              </body>
            </html>
            """);

        // Initial UA-only + inline-style subtree snapshot and role query.
        var snap1 = await page.AccessibilitySnapshotAsync();
        snap1.Should().Contain("- button \"Plain\"");
        snap1.Should().Contain("- button \"VisibleChild\"");
        snap1.Should().NotContain("HiddenAttr");
        snap1.Should().NotContain("DialogBtn");
        snap1.Should().NotContain("PopoverBtn");
        snap1.Should().NotContain("HiddenVis");
        (await page.CountAsync("role=button")).Should().Be(2);

        // Open dialog and popover dynamically — cached traversal must invalidate and expose both buttons.
        await page.EvaluateAsync("""
            document.getElementById('dlg').setAttribute('open', '');
            document.getElementById('pop').showPopover();
            """);
        var snap2 = await page.AccessibilitySnapshotAsync();
        snap2.Should().Contain("- button \"DialogBtn\"");
        snap2.Should().Contain("- button \"PopoverBtn\"");
        (await page.CountAsync("role=button")).Should().Be(4);

        // Inject an author stylesheet overriding [hidden] — must exit the UA-only fast path and show HiddenAttr.
        await page.EvaluateAsync("""
            const style = document.createElement('style');
            style.textContent = '[hidden] { display: inline-block; }';
            document.head.appendChild(style);
            """);
        var snap3 = await page.AccessibilitySnapshotAsync();
        snap3.Should().Contain("- button \"HiddenAttr\"");
        (await page.CountAsync("role=button")).Should().Be(5);
    }

    /// <summary>
    /// https://drafts.csswg.org/css-scoping-1/#flat-tree — a slotted element inherits through its slot, so a
    /// <c>visibility: hidden</c> written inside the shadow tree hides it although neither it nor an ancestor in
    /// its own tree carries a style. The UA-only fast path must not answer for a shadow host's children.
    /// </summary>
    [TestCase("<div style=\"visibility:hidden\"><slot></slot></div>")]
    [TestCase("<slot style=\"visibility:hidden\"></slot>")]
    public async Task ContentSlottedUnderAHiddenShadowAncestorIsNeitherReportedNorHit(string shadow)
    {
        await using var browser = new Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id='host'><button id='go'>Go</button></div>");
        await page.EvaluateAsync($"document.getElementById('host').attachShadow({{ mode: 'open' }}).innerHTML = '{shadow}'");

        using var scope = new AssertionScope();
        (await page.AccessibilitySnapshotAsync()).Should().NotContain("button");
        (await page.CountAsync("role=button")).Should().Be(0);
        (await page.CountAsync("#host >> role=button")).Should().Be(0);
        (await page.EvaluateAsync<string>("""
            (() => {
                const box = document.getElementById('go').getBoundingClientRect();
                return document.elementFromPoint(box.x + box.width / 2, box.y + box.height / 2)?.id ?? '';
            })()
            """)).Should().NotBe("go");
    }

    /// <summary>
    /// https://drafts.csswg.org/css-display-4/#transformations — a slotted element whose slot is in a flex
    /// container is a flex item and is blockified, so two of them name as two words. The style that makes it so
    /// is inside the shadow tree, where no ancestor walk from the slotted element goes.
    /// </summary>
    [Test]
    public async Task ContentSlottedIntoAFlexShadowWrapperNamesAsSeparateWords()
    {
        await using var browser = new Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><div id='host' role='button'><span>A</span><span>B</span></div>");
        await page.EvaluateAsync("""
            document.getElementById('host').attachShadow({ mode: 'open' }).innerHTML =
                '<div style="display:flex"><slot></slot></div>';
            """);

        (await page.AccessibilitySnapshotAsync()).Should().Contain("- button \"A B\"");
        (await page.CountAsync("role=button[name=\"A B\"s]")).Should().Be(1);
    }

    /// <summary>
    /// The UA-only fast path stands in for the cascade, so it must say what the cascade says for every element
    /// it can be asked about. HTML's suggested rendering (<c>HtmlDisplay</c>) is not the same table: it calls
    /// <c>option</c> and <c>optgroup</c> blocks, and the UA style sheet declares neither.
    /// </summary>
    [Test]
    public void UserAgentDisplayFastPathAgreesWithTheCascade()
    {
        string[] names =
        [
            "a", "address", "area", "article", "aside", "base", "basefont", "blockquote", "body", "button",
            "caption", "center", "col", "colgroup", "datalist", "dd", "details", "dialog", "dir", "div", "dl",
            "dt", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3", "h4", "h5", "h6",
            "head", "header", "hgroup", "hr", "html", "img", "input", "label", "legend", "li", "link", "listing",
            "main", "menu", "meta", "nav", "noframes", "noscript", "ol", "optgroup", "option", "p", "param",
            "plaintext", "pre", "rp", "rt", "ruby", "script", "search", "section", "select", "slot", "source",
            "span", "style", "summary", "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead",
            "title", "tr", "track", "ul", "xmp",
        ];
        (string Name, string Attribute, string Value)[] variants =
        [
            ("dialog", "open", ""),
            ("div", "hidden", ""),
            ("div", "hidden", "until-found"),
            ("div", "hidden", "UNTIL-FOUND"),
            ("input", "type", "HIDDEN"),
            ("option", "hidden", ""),
        ];

        var document = PageFixture.Parse("<!doctype html><body></body>");
        var body = document.DocumentElement!.LastChild!;
        var elements = new List<(string Label, Element Element)>();
        foreach (var name in names)
        {
            var element = document.CreateElementNS(Namespaces.Html, name);
            body.AppendChild(element);
            elements.Add((name, element));
        }

        foreach (var (name, attribute, value) in variants)
        {
            var element = document.CreateElementNS(Namespaces.Html, name);
            element.SetAttribute(attribute, value);
            body.AppendChild(element);
            elements.Add(($"{name}[{attribute}={value}]", element));
        }

        var visibility = new ElementVisibility(useComputedStyle: true);
        var traversal = visibility.CreateTraversal(document)!;
        traversal.CanUseUserAgentVisibilityFastPath(document).Should().BeTrue();

        using var scope = new AssertionScope();
        foreach (var (label, element) in elements)
        {
            var cascaded = Jint.Browser.Dom.Views.CssCascade.ValueOf(traversal.Of(element), "display");
            visibility.DisplayOnly(element, traversal).Should().Be(cascaded, label);
        }
    }

    /// <summary>
    /// https://w3c.github.io/accname/#comp_labelledby — a referenced listbox with nothing selected names from
    /// its content: the options' text, or an <c>optgroup</c>'s <c>label</c>. The cascade leaves both elements
    /// inline, so those run together, and an author style sheet about something else must not change that.
    /// </summary>
    [TestCase("<option>A</option><option>B</option>", "AB")]
    [TestCase("<optgroup label='one'><option>A</option></optgroup><optgroup label='two'><option>B</option></optgroup>", "onetwo")]
    public async Task OptionsNamingAnotherElementReadTheSameWithAndWithoutAnAuthorStyleSheet(string options, string expected)
    {
        await using var browser = new Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($"<!doctype html><select multiple id='l'>{options}</select><button aria-labelledby='l'></button>");

        using var scope = new AssertionScope();
        (await page.AccessibilitySnapshotAsync()).Should().Contain($"- button \"{expected}\"", "there is no author style sheet");

        await page.EvaluateAsync("document.head.appendChild(document.createElement('style')).textContent = 'p { color: red }'");
        (await page.AccessibilitySnapshotAsync()).Should().Contain($"- button \"{expected}\"", "the cascade answers");
    }

    private static void CollectByRole(AxNode node, string role, List<AxNode> output)
    {
        if (string.Equals(node.Role, role, StringComparison.Ordinal))
        {
            output.Add(node);
        }

        foreach (var child in node.Children)
        {
            CollectByRole(child, role, output);
        }
    }

    private static AxNode? FindByElementId(AxNode node, string id)
    {
        if (node.Element is { } element && string.Equals(element.GetAttribute("id"), id, StringComparison.Ordinal))
        {
            return node;
        }

        foreach (var child in node.Children)
        {
            if (FindByElementId(child, id) is { } match)
            {
                return match;
            }
        }

        return null;
    }

    private static bool IsFocusable(AxNode node)
    {
        foreach (var prop in node.Properties)
        {
            if (prop.Name == AxPropertyName.Focusable)
            {
                return string.Equals(prop.Value.ToDisplayString(), "true", StringComparison.Ordinal);
            }
        }

        return false;
    }
}
