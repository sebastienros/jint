namespace Jint.Browser;

/// <summary>Measures text for the pages of a <see cref="Browser"/>, which have no fonts of their own.</summary>
/// <remarks>
/// <para>
/// A page calls it on its own thread while something reads geometry: a script, a <see cref="Page"/> member, a protocol
/// command or a <c>ResizeObserver</c>. Each page has a thread, so one measurer is called from several threads at once.
/// </para>
/// <para>
/// It must not call the <see cref="Page"/> it measures for, close its context or browser, or wait for something that does:
/// the page waits for the measurer. Such a call on the measurer's own thread fails with an
/// <see cref="InvalidOperationException"/>. One made on another thread is not noticed, and waiting for it never ends.
/// </para>
/// <para>
/// An exception it throws reaches whoever reads the geometry as the inner exception of an <see cref="InvalidOperationException"/>, which
/// a script cannot catch.
/// </para>
/// <para>
/// The same arguments must give the same size for as long as the browser lives: answers are cached. A font that a page
/// loads is not passed on.
/// </para>
/// <para>
/// A call cannot be interrupted, and not every call counts against <see cref="BrowserOptions.MaxTaskDuration"/>. The text
/// comes from the page, so limit your own work.
/// </para>
/// </remarks>
public abstract class TextMeasurer
{
    // An abstract class rather than a delegate, so that a member such as the metrics of one line can be added later.

    /// <summary>Initializes a new instance of the <see cref="TextMeasurer"/> class.</summary>
    protected TextMeasurer()
    {
    }

    /// <summary>Returns the size of the runs, laid out as one paragraph wrapped at a width.</summary>
    /// <param name="runs">The text in order, one run for each text node, with the style of the element that holds it.</param>
    /// <param name="availableWidth">
    /// The width to wrap at, in CSS pixels. <see cref="double.PositiveInfinity"/> breaks lines only where the text forces
    /// it, and <c>0</c> at every opportunity. A line that cannot break may be wider.
    /// </param>
    /// <returns>The size. A width or height that is negative or not finite is refused with an <see cref="InvalidOperationException"/>.</returns>
    /// <remarks>
    /// The text is as the document has it: collapsing white space, <see cref="TextStyle.TextTransform"/> and the rest of
    /// the style are the measurer's to apply.
    /// </remarks>
    public abstract TextSize Measure(ReadOnlySpan<TextRun> runs, double availableWidth);
}

/// <summary>A piece of text in one style.</summary>
/// <param name="Text">The text, with its white space as the document has it.</param>
/// <param name="Style">The style of the element that holds the text.</param>
public readonly record struct TextRun(string Text, TextStyle Style);

/// <summary>The size of laid out text, in CSS pixels.</summary>
/// <param name="Width">The width of the widest line.</param>
/// <param name="Height">The height of all lines.</param>
public readonly record struct TextSize(double Width, double Height);

/// <summary>The properties of an element that decide how large its text is.</summary>
/// <remarks>
/// <para>
/// Every string is what <c>getComputedStyle(element)</c> answers for the property. Styles compare by value, so one can be
/// part of a cache key.
/// </para>
/// <para>
/// Treat a value you cannot read, such as <c>calc(1px + 2%)</c>, as the default of its property, and do not throw for it.
/// </para>
/// </remarks>
public sealed record TextStyle
{
    /// <summary>Gets the <c>font-family</c> list. Defaults to <c>serif</c>.</summary>
    public string FontFamily { get; init; } = "serif";

    /// <summary>Gets the computed <c>font-size</c> in CSS pixels. Defaults to 16.</summary>
    public double FontSize { get; init; } = 16;

    /// <summary>Gets the <c>font-weight</c>, a number from 1 to 1000. Defaults to <c>400</c>.</summary>
    public string FontWeight { get; init; } = "400";

    /// <summary>Gets the <c>font-style</c>. Defaults to <c>normal</c>.</summary>
    public string FontStyle { get; init; } = "normal";

    /// <summary>Gets the <c>line-height</c>: <c>normal</c>, a number or a length in pixels. Defaults to <c>normal</c>.</summary>
    public string LineHeight { get; init; } = "normal";

    /// <summary>Gets the <c>letter-spacing</c>: <c>normal</c> or a length in pixels. Defaults to <c>normal</c>.</summary>
    public string LetterSpacing { get; init; } = "normal";

    /// <summary>Gets the <c>word-spacing</c>, a length in pixels or a percentage. Defaults to <c>0px</c>.</summary>
    public string WordSpacing { get; init; } = "0px";

    /// <summary>
    /// Gets the <c>white-space</c>: a name such as <c>pre-wrap</c>, or for a combination without one its
    /// <c>white-space-collapse</c> and <c>text-wrap-mode</c>, as in <c>break-spaces nowrap</c>. Defaults to <c>normal</c>.
    /// </summary>
    public string WhiteSpace { get; init; } = "normal";

    /// <summary>Gets the <c>text-transform</c>, which is not applied to the text of a run. Defaults to <c>none</c>.</summary>
    public string TextTransform { get; init; } = "none";

    /// <summary>Gets the <c>direction</c>. Defaults to <c>ltr</c>.</summary>
    public string Direction { get; init; } = "ltr";
}
