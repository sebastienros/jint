using Jint.HtmlParser;
using Jint.HtmlParser.Css.Model;
using Jint.HtmlParser.Css.Values;

namespace Jint.Browser.Styling;

// HTML Rendering §15.3.1: the supported display rules from the HTML user-agent sheet, §15.3.3's popover rules
// (https://html.spec.whatwg.org/multipage/rendering.html#flow-content-3), and §15.3.5's bidirectional text rules.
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
        table { display: table; }
        caption { display: table-caption; }
        colgroup { display: table-column-group; }
        col { display: table-column; }
        thead { display: table-header-group; }
        tbody { display: table-row-group; }
        tfoot { display: table-footer-group; }
        tr { display: table-row; }
        td, th { display: table-cell; }
        button, input, select, textarea { display: inline-block; }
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
    // The UA stylesheet is read-only, unowned, never exposed to script, and identical for every document.
    // Materialize its rules once per process so new pages skip parsing and copying all UA declarations.
    private static readonly NativeCssSheet Shared = CreateShared();

    private static NativeCssSheet CreateShared()
    {
        var work = new CssValueWork(default);
        var sheet = NativeCssParsing.CreateSheet(Source, work);
        NativeCssParsing.ReadRules(sheet.Rules, work);
        return new(sheet, NativeCssOrigin.UserAgent, Namespaces.Html);
    }

    internal static NativeCssSheet Sheet(Document document, CssValueWork work)
    {
        work.Charge(1);
        return Shared;
    }

}
