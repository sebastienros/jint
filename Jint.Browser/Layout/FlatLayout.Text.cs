using Jint.HtmlParser;
using Jint.Browser.Dom.Views;

namespace Jint.Browser.Layout;

// What a TextMeasurer changes in the model: text has a width. Every entry here is behind one null check of the measurer,
// so that a page without one reads no style and walks no text node for it.
internal sealed partial class FlatLayout
{
    internal sealed partial class SizeQuery
    {
        private Dictionary<Element, InlineText>? _inlineText;
        private Dictionary<Element, TextStyle>? _textStyles;
        private Dictionary<(TextParagraph Paragraph, double Available), TextSize>? _textSizes;

        /// <summary>
        /// The width of <paramref name="element"/>'s own text wrapped at <paramref name="available"/>, its widest line;
        /// <see langword="false"/> when it has none.
        /// </summary>
        private bool TryTextWidth(Element element, double available, out double width)
        {
            width = 0;
            var text = InlineTextOf(element);
            foreach (var paragraph in text.Paragraphs)
            {
                width = Math.Max(width, SizeOf(paragraph, available).Width);
            }

            return !text.IsEmpty;
        }

        /// <summary>
        /// What inline box <paramref name="child"/> adds beside the measured lines of its parent, which have its text
        /// already: that text and the child's own padding and border, or nothing when it has neither.
        /// <see langword="false"/> for a box that is not inline or holds one that is not.
        /// </summary>
        private bool TryInlineWidth(Element child, double available, out double width)
        {
            width = 0;
            if (InlineText.IsReplacedOrControl(child) || !IsInline(child) || !InlineTextOf(child).OnlyInline)
            {
                return false;
            }

            var inset = IntrinsicInset(child);
            if (inset > 0)
            {
                TryTextWidth(child, available, out width);
                width += inset;
            }

            return true;
        }

        // The measurer's answer, once per query for equal runs at one width.
        private TextSize SizeOf(TextParagraph paragraph, double available)
        {
            if (_textSizes is not null && _textSizes.TryGetValue((paragraph, available), out var size))
            {
                return size;
            }

            // The call cannot be interrupted, so a budget that is spent ends the read before another one.
            token.ThrowIfCancellationRequested();
            checkpoint?.Invoke();
            size = measurer!.Measure(paragraph.Runs, available);
            if (!IsSize(size.Width) || !IsSize(size.Height))
            {
                throw new InvalidOperationException(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"The text measurer answered {size.Width} x {size.Height}. A size must be finite and not negative."));
            }

            size = new(Math.Min(size.Width, ResolvedLengths.MaxPixels), Math.Min(size.Height, ResolvedLengths.MaxPixels));
            (_textSizes ??= new())[(paragraph, available)] = size;
            return size;

            static bool IsSize(double value) => double.IsFinite(value) && value >= 0;
        }

        /// <summary>
        /// The inline content of <paramref name="element"/>'s box (https://www.w3.org/TR/CSS2/visuren.html#inline-formatting):
        /// its child text and the text of its inline boxes, in tree order, one run for each text node.
        /// </summary>
        /// <remarks>
        /// The text of a <c>display: contents</c> child belongs to the box around it. A <c>&lt;br&gt;</c> ends a paragraph,
        /// and so does a block-level child, which divides the text around it into anonymous blocks
        /// (https://www.w3.org/TR/CSS2/visuren.html#anonymous-block-level), or a child of a flex or grid container, which is
        /// an item between the text (https://drafts.csswg.org/css-flexbox/#flex-items). An inline-block, a replaced element
        /// or a float is passed over: its own box counts beside the text, and the line goes on after it.
        /// </remarks>
        private InlineText InlineTextOf(Element element)
        {
            if (_inlineText is null || !_inlineText.TryGetValue(element, out var text))
            {
                text = CollectInlineText(element);
                (_inlineText ??= new(ReferenceEqualityComparer.Instance)).Add(element, text);
            }

            return text;
        }

        private InlineText CollectInlineText(Element element)
        {
            var flow = FlexRow.ArrangementOf(element, cascade) == FlexRow.Arrangement.Flow;
            var onlyInline = true;
            var blank = true;
            List<TextRun>? runs = null;
            List<TextParagraph>? paragraphs = null;
            for (var node = element.FirstChild; node is not null;)
            {
                Step();
                var enter = false;
                if (node is Text { Data.Length: > 0 } text)
                {
                    if (TextStyleOf((Element) text.ParentNode!) is { } style)
                    {
                        (runs ??= []).Add(new TextRun(text.Data, style));
                        blank = blank && InlineText.Collapses(text.Data, style.WhiteSpace);
                    }
                }
                else if (node is Element child)
                {
                    switch (KindOf(child))
                    {
                        case BoxKind.Contents:
                            enter = true;
                            break;
                        case BoxKind.Box when IsOutOfFlow(child, cascade):
                            if (!flow) EndParagraph();
                            break;
                        case BoxKind.Box when child is { NamespaceUri: Namespaces.Html, LocalName: "br" }:
                            EndParagraph();
                            break;
                        case BoxKind.Box when flow && !InlineText.IsReplacedOrControl(child) && IsInline(child):
                            enter = true;
                            break;
                        case BoxKind.Box:
                            onlyInline = false;
                            if (!flow || IsBlockLevel(child)) EndParagraph();
                            break;
                    }
                }

                node = Following(node, enter);
            }

            EndParagraph();
            return new InlineText(paragraphs is null || IsInsideFallback(element) ? [] : [.. paragraphs], onlyInline);

            // White space beside other text is the measurer's to collapse; text that is nothing else makes no line box.
            void EndParagraph()
            {
                if (runs is { Count: > 0 } && !blank)
                {
                    (paragraphs ??= []).Add(new TextParagraph([.. runs]));
                }

                runs?.Clear();
                blank = true;
            }

            Node? Following(Node from, bool enter)
            {
                var next = enter ? from.FirstChild : null;
                while (next is null && !ReferenceEquals(from, element))
                {
                    Step();
                    next = from.NextSibling;
                    from = from.ParentNode!;
                }

                return next;
            }
        }

        // Whether element is, or is inside, an element that draws something else than its children.
        private bool IsInsideFallback(Element element)
        {
            for (Element? current = element; current is not null; current = current.ParentNode as Element)
            {
                Step();
                if (InlineText.IsDrawnWithoutText(current))
                {
                    return true;
                }
            }

            return false;
        }

        // A box that ends the line before it (https://drafts.csswg.org/css-display-3/#block-level): neither inline-level nor a float.
        private bool IsBlockLevel(Element element)
            => cascade?.LayoutOf(element) is { } style
                && CssCascade.ValueOf(style, "display") is { } display && !display.StartsWith("inline", StringComparison.Ordinal) && display != "ruby"
                && CssCascade.ValueOf(style, "float") is null or "" or "none";

        private TextStyle? TextStyleOf(Element element)
        {
            if (_textStyles is not null && _textStyles.TryGetValue(element, out var style))
            {
                return style;
            }

            if (cascade?.LayoutOf(element) is not { } computed)
            {
                return null;
            }

            style = ResolvedStyle.TextStyleOf(computed, ViewportOf());
            (_textStyles ??= new(ReferenceEqualityComparer.Instance)).Add(element, style);
            return style;
        }

        /// <summary>
        /// The width of an inline-level box that shrinks to fit (https://www.w3.org/TR/CSS2/visudet.html#shrink-to-fit-float),
        /// with its padding and border: an inline box, or an inline-block with an <c>auto</c> width, that holds text and
        /// nothing but text and inline boxes; or a horizontal inline-flex row with an <c>auto</c> width, around its items and
        /// its text. <see langword="null"/> for every other box, which is as wide as without a measurer: one around a
        /// block-level box, an image or a form control, those themselves, an SVG element, and one with nothing to measure.
        /// </summary>
        private double? ShrunkWidth(Element element, Styling.NativeCssComputedStyle style, double available)
        {
            if (InlineText.IsReplacedOrControl(element) || BoxParent(element) is not { } parent
                || FlexRow.ArrangementOf(parent, cascade) != FlexRow.Arrangement.Flow)
            {
                return null;
            }

            var shrinks = CssCascade.ValueOf(style, "display") switch
            {
                "inline" => IsInline(element) && IsOnlyText(element),
                "inline-block" => HasAutoWidth(style) && IsOnlyText(element),
                "inline-flex" => HasAutoWidth(style) && FlexRow.IsHorizontal(element, cascade) && HasItems(element),
                _ => false,
            };
            if (!shrinks)
            {
                return null;
            }

            var (left, right) = Inset(style, available);
            return ShrinkToFit(element, available - left - right) + left + right;

            static bool HasAutoWidth(Styling.NativeCssComputedStyle style)
                => CssCascade.ValueOf(style, "width") is null or "" or "auto" && CssCascade.ValueOf(style, "float") is null or "" or "none";
        }

        private bool IsOnlyText(Element element) => InlineTextOf(element) is { OnlyInline: true, IsEmpty: false };

        private bool HasItems(Element element)
        {
            foreach (var child in Children(element))
            {
                Step();
                if (!IsOutOfFlow(child, cascade)) return true;
            }

            return !InlineTextOf(element).IsEmpty;
        }

        /// <summary>
        /// The shrink-to-fit width of a box's content (https://www.w3.org/TR/CSS2/visudet.html#shrink-to-fit-float):
        /// <c>min(max(preferred minimum width, available width), preferred width)</c>.
        /// </summary>
        private double ShrinkToFit(Element element, double available)
        {
            var preferred = PreferredContentWidth(element, 0);
            return preferred <= available ? preferred
                : Math.Min(preferred, Math.Max(available, PreferredContentWidth(element, 0, minimum: true)));
        }

        /// <summary>
        /// The content contribution of a flex item that is not a row itself, for its automatic basis and its automatic
        /// minimum: its preferred or its min-content width, and its padding and border, which a row's includes as well.
        /// An image, an input or another element without text of its own stays one row wide.
        /// </summary>
        private double MeasuredContent(Element element, int depth, bool minimum)
        {
            if (depth >= IntrinsicDepth || InlineText.IsDrawnWithoutText(element))
            {
                return RowHeight;
            }

            var cache = minimum ? _minContent ??= new() : _maxContent ??= new();
            if (!cache.TryGetValue((element, depth), out var width))
            {
                width = PreferredContentWidth(element, depth, minimum) + IntrinsicInset(element);
                cache[(element, depth)] = width;
            }

            return width;
        }
    }
}
