using Jint.HtmlParser;
using Jint.HtmlParser.Css.Model;
using Jint.HtmlParser.Css.Values;

namespace Jint.Browser.Styling;

// HTML Rendering §15.3.1: the supported display rules from the HTML user-agent sheet, the font rules of §15.3.3 (flow
// content), §15.3.4 (phrasing content), §15.3.6 (headings), §15.3.8 (tables) and §15.5.16 (an option group), what §15.3.10
// and §15.5.16 keep form controls from inheriting, §15.3.3's popover rules
// (https://html.spec.whatwg.org/multipage/rendering.html#flow-content-3), §15.3.5's bidirectional text rules, and the
// box-sizing of §15.3.8's tables (https://html.spec.whatwg.org/multipage/rendering.html#tables-2) and §15.3.10's form
// controls (https://html.spec.whatwg.org/multipage/rendering.html#form-controls).
// https://html.spec.whatwg.org/multipage/rendering.html#the-css-user-agent-style-sheet-and-presentational-hints
internal static class NativeCssBrowserDefaults
{
    private const string Source = """
        html, body, address, article, aside, blockquote, center, details, dialog, dir, div,
        dl, dt, dd, fieldset, figcaption, figure, footer, form, h1, h2, h3, h4, h5, h6,
        header, hgroup, hr, legend, listing, main, menu, nav, ol, p, plaintext, pre,
        search, section, summary, ul, xmp { display: block; }
        head, base, basefont, link, meta, title, style, script, template, area, datalist,
        param, source, track, noframes { display: none; }
        li { display: list-item; }
        table { display: table; box-sizing: border-box; }
        caption { display: table-caption; }
        colgroup { display: table-column-group; }
        col { display: table-column; }
        thead { display: table-header-group; }
        tbody { display: table-row-group; }
        tfoot { display: table-footer-group; }
        tr { display: table-row; }
        td, th { display: table-cell; }
        button, input, select, textarea { display: inline-block; }
        input:is([type="radio" i], [type="checkbox" i], [type="reset" i], [type="button" i], [type="submit" i],
        [type="color" i], [type="search" i]), select, button { box-sizing: border-box; }
        input[type="hidden" i], dialog:not([open]), [hidden]:not([hidden="until-found" i]) { display: none; }
        [popover]:not(:popover-open):not(dialog[open]) { display: none; }
        dialog:popover-open { display: block; }
        [popover] { position: fixed; inset: 0; width: fit-content; height: fit-content; margin: auto; border: solid;
            padding: 0.25em; overflow: auto; }
        ruby { display: ruby; }
        rt { display: ruby-text; }
        rp { display: none; }
        slot { display: contents; }
        pre, listing, plaintext, xmp { white-space: pre; }
        textarea { white-space: pre-wrap; }
        address, cite, dfn, em, i, var { font-style: italic; }
        b, strong, optgroup { font-weight: bolder; }
        h1, h2, h3, h4, h5, h6, th { font-weight: bold; }
        h1 { font-size: 2em; }
        h2 { font-size: 1.5em; }
        h3 { font-size: 1.17em; }
        h5 { font-size: 0.83em; }
        h6 { font-size: 0.67em; }
        listing, plaintext, pre, xmp, code, kbd, samp, tt { font-family: monospace; }
        big { font-size: larger; }
        small, sub, sup { font-size: smaller; }
        sub, sup { line-height: normal; }
        input, select, button, textarea { letter-spacing: initial; word-spacing: initial; line-height: initial;
            text-transform: initial; }
        nobr { white-space: nowrap; }
        nobr wbr { white-space: normal; }
        [dir="ltr" i] { direction: ltr; }
        [dir="rtl" i] { direction: rtl; }
        address, blockquote, center, div, figure, figcaption, footer, form, header, hr,
        legend, listing, main, p, plaintext, pre, search, xmp { unicode-bidi: isolate; }
        bdi, output { unicode-bidi: isolate; }
        bdo, bdo[dir] { unicode-bidi: isolate-override; }
        textarea[dir="auto" i], pre[dir="auto" i] { unicode-bidi: plaintext; }
        """;

    // The rule §15.3.10 adds in quirks mode, and the fonts of the one §15.3.8 does.
    private const string QuirksSource = Source + """

        input:not([type="image" i]), textarea { box-sizing: border-box; }
        table { font-weight: initial; font-style: initial; font-variant: initial; font-size: initial; line-height: initial; }
        """;

    // The UA stylesheet is read-only, unowned, never exposed to script, and identical for every document of a mode.
    // Materialize its rules once per process so new pages skip parsing and copying all UA declarations.
    private static readonly NativeCssSheet Shared = CreateShared(Source);

    // A class of its own, so that a process with no document in quirks mode never parses it.
    private static class Quirks
    {
        internal static readonly NativeCssSheet Shared = CreateShared(QuirksSource);
    }

    private static NativeCssSheet CreateShared(string source)
    {
        var work = new CssValueWork(default);
        var sheet = NativeCssParsing.CreateSheet(source, work);
        NativeCssParsing.ReadRules(sheet.Rules, work);
        return new(sheet, NativeCssOrigin.UserAgent, Namespaces.Html);
    }

    internal static NativeCssSheet Sheet(Document document, CssValueWork work)
    {
        work.Charge(1);
        return document.Mode == DocumentMode.Quirks ? Quirks.Shared : Shared;
    }
}
