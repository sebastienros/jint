#nullable enable

using System.Text;
using Jint.Browser.Styling;
using Jint.HtmlParser;
using Jint.HtmlParser.Css.Media;
using Jint.HtmlParser.Css.Model;
using Jint.HtmlParser.Css.Selectors;
using Jint.HtmlParser.Css.Values;

namespace Jint.Tests.HtmlParser;

/// <summary>
/// Hardening and algorithmic-complexity validation tests across CSS syntax, Selectors, HTML tokenization/tree
/// construction, and native DOM tree operations.
/// </summary>
public sealed class HardeningTests
{
    private const int TightStackSize = 512 * 1024;
    private static readonly TimeSpan Ceiling = TimeSpan.FromSeconds(20);

    private static Element? Query(Node root, string selector)
    {
        var work = new SelectorMatchWork(root, default);
        return SelectorMatcher.QuerySelector(SelectorCompiler.Compile(selector, null, default), root, default, ref work);
    }

    private static IReadOnlyList<Element> QueryAll(Node root, string selector)
        => SelectorMatcher.QuerySelectorAll(SelectorCompiler.Compile(selector, null, default), root);

    [Test]
    public void CssDeeplyNestedBlocksDoNotOverflowTheStack()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Depth = 4_000;
                var builder = new StringBuilder(Depth * 20 + 32);
                for (var i = 0; i < Depth; i++)
                {
                    builder.Append("@media screen { ");
                }

                builder.Append("div { display: flex; width: ");
                for (var i = 0; i < 1_000; i++)
                {
                    builder.Append("calc(");
                }

                builder.Append("10px");
                builder.Append(')', 1_000);
                builder.Append("; }");
                for (var i = 0; i < Depth; i++)
                {
                    builder.Append(" }");
                }

                var css = builder.ToString();
                var syntax = MarkupParser.ParseCss(css);
                syntax.Rules.Should().ContainSingle();

                var sheet = CssStyleSheet.Parse(css);
                sheet.Rules.Count.Should().Be(1);
            },
            joinTimeout: Ceiling,
            maxStackSize: TightStackSize);
    }

    [TestCase(":is(", ")")]
    [TestCase(":where(", ")")]
    [TestCase(":not(", ")")]
    [TestCase(":nth-child(1n of ", ")")]
    public void SelectorsDeeplyNestedDoNotOverflowTheStack(string open, string close)
    {
        DedicatedThread.Run(
            () =>
            {
                const int Depth = 2_000;
                var builder = new StringBuilder(Depth * (open.Length + close.Length) + 16);
                for (var i = 0; i < Depth; i++)
                {
                    builder.Append(open);
                }

                builder.Append(".target");
                for (var i = 0; i < Depth; i++)
                {
                    builder.Append(close);
                }

                var selector = builder.ToString();
                var document = MarkupParser.ParseHtml("<div><span class='target'></span></div>");
                var target = Query(document, "span")!;

                _ = Query(document, selector);

                var sheet = CssStyleSheet.Parse($"{selector} {{ width: 42px; }}");
                var query = new NativeCssQuery(
                    document,
                    [new(sheet, NativeCssOrigin.Author)],
                    [],
                    new CssMediaEnvironment(),
                    new(document, null, null, null),
                    new CssValueWork(default),
                    readInlineAttributes: true);
                var work = new SelectorMatchWork(document, default);
                _ = query.GetProperty(target, "width", ref work);
            },
            joinTimeout: Ceiling,
            maxStackSize: TightStackSize);
    }

    [Test]
    public void SelectorsDeeplyNestedHasDoNotOverflowTheStack()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Depth = 2_000;

                // Selectors 4 §4.5 disallows `:has()` inside `:has()`, so deep `:has(:has(...))` must reject
                // with SelectorParseException without overflowing the stack; `:has(:is(:is(...)))` is valid.
                var invalidHas = new StringBuilder(Depth * 6 + 16);
                var validHas = new StringBuilder(Depth * 5 + 16);
                validHas.Append("div:has(");
                for (var i = 0; i < Depth; i++)
                {
                    invalidHas.Append(":has(");
                    validHas.Append(":is(");
                }

                invalidHas.Append(".target");
                validHas.Append(".target");
                invalidHas.Append(')', Depth);
                validHas.Append(')', Depth + 1);

                Assert.Throws<SelectorParseException>(() => SelectorCompiler.Compile(invalidHas.ToString(), null, default));

                var document = MarkupParser.ParseHtml("<div><span class='target'></span></div>");
                var div = Query(document, "div")!;
                Query(document, validHas.ToString()).Should().BeSameAs(div);
            },
            joinTimeout: Ceiling,
            maxStackSize: TightStackSize);
    }

    [Test]
    public void SelectorsLongChainOfCompoundsDoNotOverflowTheStack()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Depth = 2_500;
                var selectorBuilder = new StringBuilder(Depth * 6 + 16);
                var htmlBuilder = new StringBuilder(Depth * 11 + 32);
                for (var i = 0; i < Depth; i++)
                {
                    if (i > 0)
                    {
                        selectorBuilder.Append(i % 2 == 0 ? " > " : " ");
                    }

                    selectorBuilder.Append("div");
                    htmlBuilder.Append("<div>");
                }

                selectorBuilder.Append(" > span.leaf");
                htmlBuilder.Append("<span class='leaf'></span>");
                for (var i = 0; i < Depth; i++)
                {
                    htmlBuilder.Append("</div>");
                }

                var document = MarkupParser.ParseHtml(htmlBuilder.ToString());
                var matched = Query(document, selectorBuilder.ToString());
                matched.Should().NotBeNull();
                matched!.LocalName.Should().Be("span");
            },
            joinTimeout: Ceiling,
            maxStackSize: TightStackSize);
    }

    /// <summary>
    /// CSS Nesting §4: <c>.a { &amp; b, &amp; { &amp; b, &amp; { … } } }</c> shares parent selector nodes across
    /// multiple <c>&amp;</c> references, creating <c>2^40</c> logical paths over 40 distinct AST nodes.
    /// Specificity computation, selector matching (including <c>:has(&amp;)</c> / <c>:nth-child(1 of &amp;)</c>),
    /// and Browser's <see cref="NativeCssQuery"/> rule-plan builder must all run in polynomial/linear work.
    /// </summary>
    [Test]
    public void CssDeeplyNestedRulesWithSeveralNestingSelectorsCompleteInLinearTime()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Depth = 40;
                var builder = new StringBuilder(Depth * 24 + 128);
                builder.Append(".a { ");
                for (var i = 0; i < Depth; i++)
                {
                    builder.Append("& b, & { ");
                }

                builder.Append("width: 100px; color: rgb(1, 2, 3); &:hover, &:has(&), &:nth-child(1 of &) { width: 200px; }");
                for (var i = 0; i < Depth; i++)
                {
                    builder.Append(" }");
                }

                builder.Append(" }");

                var document = MarkupParser.ParseHtml("<div><div class='a'><b></b></div></div>");
                var host = Query(document, ".a")!;
                var sheet = CssStyleSheet.Parse(builder.ToString());
                var query = new NativeCssQuery(
                    document,
                    [new(sheet, NativeCssOrigin.Author)],
                    [],
                    new CssMediaEnvironment(),
                    new(document, null, null, null),
                    new CssValueWork(default),
                    readInlineAttributes: true);
                var work = new SelectorMatchWork(document, default);
                query.GetProperty(host, "width", ref work).Text.Should().Be("200px");
                query.GetProperty(host, "color", ref work).Text.Should().Be("rgb(1, 2, 3)");
            },
            joinTimeout: Ceiling,
            maxStackSize: TightStackSize);
    }

    /// <summary>
    /// HTML §13.2.5.32: duplicate attributes on a start tag keep the first occurrence and must be detected in
    /// linear time even with tens of thousands of attributes.
    /// </summary>
    [Test]
    public void HtmlManyAttributesDuplicatesAreFoundInLinearTime()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Count = 80_000;
                var builder = new StringBuilder(Count * 14 + 64);
                builder.Append("<div");
                for (var i = 0; i < Count; i++)
                {
                    builder.Append(" a").Append(i).Append('=').Append(i);
                }

                builder.Append(" a0=dup a40000=dup a79999=dup></div>");

                var document = MarkupParser.ParseHtml(builder.ToString());
                var div = Query(document, "div")!;
                div.AttributeCount.Should().Be(Count);
                div.GetAttribute("a0").Should().Be("0");
                div.GetAttribute("a40000").Should().Be("40000");
                div.GetAttribute("a79999").Should().Be("79999");
            },
            joinTimeout: Ceiling,
            maxStackSize: DedicatedThread.DefaultStackSize);
    }

    /// <summary>
    /// HTML §13.2.2.5: dense streams of input-stream preprocessing / character errors (NULs, CRs, noncharacters)
    /// must tokenize in linear time.
    /// </summary>
    [Test]
    public void HtmlManyCharactersWithInputStreamErrorsAreTokenizedInLinearTime()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Repeats = 100_000;
                var builder = new StringBuilder(Repeats * 4 + 32);
                builder.Append("<p>");
                for (var i = 0; i < Repeats; i++)
                {
                    builder.Append('\0').Append('\r').Append('\uFDD0').Append('a');
                }

                builder.Append("</p>");
                var document = MarkupParser.ParseHtml(builder.ToString());
                var p = Query(document, "p")!;
                var totalChars = 0;
                for (var child = p.FirstChild; child is not null; child = child.NextSibling)
                {
                    totalChars += ((Text) child).Data.Length;
                }

                totalChars.Should().Be(Repeats * 3);
            },
            joinTimeout: Ceiling,
            maxStackSize: DedicatedThread.DefaultStackSize);
    }

    /// <summary>
    /// HTML §13.2.6.4.7: subsequent <c>&lt;html&gt;</c> and <c>&lt;body&gt;</c> start tags merge missing
    /// attributes onto the existing elements and must do so in linear time rather than scanning existing
    /// attributes quadratically.
    /// </summary>
    [Test]
    public void HtmlRepeatedHtmlAndBodyTagsWithManyAttributesAddMissingAttributesInLinearTime()
    {
        DedicatedThread.Run(
            () =>
            {
                const int Half = 50_000;
                var builder = new StringBuilder(Half * 60);
                builder.Append("<html");
                for (var i = 0; i < Half; i++)
                {
                    builder.Append(" h").Append(i).Append("=1");
                }

                builder.Append("><body");
                for (var i = 0; i < Half; i++)
                {
                    builder.Append(" b").Append(i).Append("=1");
                }

                builder.Append("><html");
                for (var i = 0; i < Half * 2; i++)
                {
                    builder.Append(" h").Append(i).Append("=2");
                }

                builder.Append("><body");
                for (var i = 0; i < Half * 2; i++)
                {
                    builder.Append(" b").Append(i).Append("=2");
                }

                builder.Append('>');

                var document = MarkupParser.ParseHtml(builder.ToString());
                var html = document.DocumentElement!;
                var body = Query(document, "body")!;
                html.AttributeCount.Should().Be(Half * 2);
                html.GetAttribute("h0").Should().Be("1");
                html.GetAttribute("h99999").Should().Be("2");
                body.AttributeCount.Should().Be(Half * 2);
                body.GetAttribute("b0").Should().Be("1");
                body.GetAttribute("b99999").Should().Be("2");
            },
            joinTimeout: Ceiling,
            maxStackSize: DedicatedThread.DefaultStackSize);
    }

    /// <summary>
    /// HTML §13.2.4.3: Noah's Ark formatting-element comparison over elements carrying thousands of attributes
    /// must remain linear.
    /// </summary>
    [Test]
    public void HtmlFormattingElementsWithManyAttributesAreComparedInLinearTime()
    {
        DedicatedThread.Run(
            () =>
            {
                const int AttrCount = 20_000;
                var attrs = new StringBuilder(AttrCount * 12);
                for (var i = 0; i < AttrCount; i++)
                {
                    attrs.Append(" a").Append(i).Append('=').Append(i);
                }

                var tag = "<b" + attrs + ">";
                var document = MarkupParser.ParseHtml(tag + tag + tag + tag + "text</b></b></b></b>");
                Query(document, "b")!.AttributeCount.Should().Be(AttrCount);
            },
            joinTimeout: Ceiling,
            maxStackSize: DedicatedThread.DefaultStackSize);
    }

    /// <summary>
    /// HTML §4.10.7 (<c>whatwg/html#13038</c>): parsing many <c>&lt;option&gt;</c> elements and cloning a
    /// selected <c>&lt;option&gt;</c> that itself contains a <c>&lt;selectedcontent&gt;</c> must terminate
    /// without infinite recursion or quadratic blowup.
    /// </summary>
    [Test]
    public void HtmlManyOptionsAndSelectedContentCloningASelectedOptionTerminate()
    {
        DedicatedThread.Run(
            () =>
            {
                const int OptionCount = 20_000;
                var builder = new StringBuilder(OptionCount * 28 + 128);
                builder.Append("<select><button><selectedcontent></selectedcontent></button>");
                for (var i = 0; i < OptionCount; i++)
                {
                    builder.Append("<option value='").Append(i).Append("'>").Append(i).Append("</option>");
                }

                builder.Append("</select>");
                var many = MarkupParser.ParseHtml(builder.ToString());
                QueryAll(many, "option").Count.Should().Be(OptionCount);

                var selfNested = MarkupParser.ParseHtml(
                    "<select><option selected><span>pick</span><selectedcontent></selectedcontent></option></select>");
                var selectedContent = Query(selfNested, "selectedcontent");
                selectedContent.Should().NotBeNull();
            },
            joinTimeout: Ceiling,
            maxStackSize: TightStackSize);
    }

    /// <summary>
    /// DOM §4.2.2 / §4.4: <c>cloneNode(true)</c> and <c>isEqualNode</c> across deeply nested elements,
    /// <c>&lt;template&gt;</c> contents, and clonable shadow roots must run iteratively without overflowing a
    /// tight call stack.
    /// </summary>
    [Test]
    public void DomDeeplyNestedElementsTemplatesAndShadowRootsAreClonedAndCompared()
    {
        DedicatedThread.Run(
            () =>
            {
                const int ElementDepth = 10_000;
                var doc = Document.CreateHtml();
                var root = doc.CreateElement("div");
                var current = root;
                for (var i = 0; i < ElementDepth; i++)
                {
                    var next = doc.CreateElement("div");
                    next.SetAttribute("data-d", "1");
                    current.AppendChild(next);
                    current = next;
                }

                var cloned = (Element) root.CloneNode(deep: true);
                var clonedCursor = cloned;
                var walked = 0;
                while (clonedCursor.FirstChild is Element nextClone)
                {
                    nextClone.GetAttribute("data-d").Should().Be("1");
                    clonedCursor = nextClone;
                    walked++;
                }

                walked.Should().Be(ElementDepth);

                const int ShadowTemplateDepth = 1_500;
                var hostRoot = doc.CreateElement("div");
                var cursor = hostRoot;
                for (var i = 0; i < ShadowTemplateDepth; i++)
                {
                    var shadow = cursor.AttachShadow(new ShadowRootInit(ShadowRootMode.Open, Clonable: true));
                    var template = doc.CreateElement("template");
                    shadow.AppendChild(template);
                    var innerHost = doc.CreateElement("section");
                    template.TemplateContent!.AppendChild(innerHost);
                    cursor = innerHost;
                }

                var clonedShadowTree = (Element) hostRoot.CloneNode(deep: true);
                clonedShadowTree.AttachedShadowRoot.Should().NotBeNull();
            },
            joinTimeout: Ceiling,
            maxStackSize: TightStackSize);
    }
}
