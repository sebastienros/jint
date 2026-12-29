using Jint.Browser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.Parsing;

/// <summary>
/// What a child frame is once it has a document of its own
/// (<a href="https://github.com/sebastienros/jint/issues/3771">#3771</a>): the fetch, the
/// <c>load</c> at the element, what <c>contentDocument</c> answers and to whom — and the realm it
/// owns, which keeps its globals independent from the page's.
/// </summary>
public class ChildFrameTests
{
    [Test]
    public async Task AFrameGetsADocumentAndLoadArrivesAtTheElement()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child.html", "<!doctype html><html><body><p id=inner>child</p></body></html>")
            .MapHtml("/", """
                <!doctype html><html><body>
                <iframe id=f src="/child.html"></iframe>
                <script>
                  window.log = [];
                  document.getElementById('f').onload = function (e) {
                    window.log.push('load:' + e.target.id + ':' + e.target.contentDocument.getElementById('inner').textContent);
                  };
                </script>
                </body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("window.log.join('|')"))
            .Should().Be("load:f:child");

        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AFramesLoadArrivesBeforeTheWindows()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child.html", "<!doctype html><html><body>child</body></html>")
            .MapHtml("/", """
                <!doctype html><html><body>
                <iframe id=f src="/child.html"></iframe>
                <script>
                  window.log = [];
                  document.addEventListener('DOMContentLoaded', function () {
                    window.log.push('dcl:' + (document.getElementById('f').contentDocument === null ? 'none' : 'doc'));
                  });
                  document.getElementById('f').onload = function () { window.log.push('frame:' + document.readyState); };
                  window.addEventListener('load', function () { window.log.push('window:' + document.readyState); });
                </script>
                </body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        // https://html.spec.whatwg.org/multipage/parsing.html#the-end — DOMContentLoaded does not wait for a
        // frame, step 6 spins until nothing delays the load event (an <iframe> does), and only then does
        // readyState become "complete" and load fire at the window.
        (await loopback.Page.EvaluateAsync<string>("window.log.join('|')"))
            .Should().Be("dcl:doc|frame:interactive|window:complete");
    }

    [Test]
    public async Task ANestedFrameLoadsBeforeTheFrameThatHoldsIt()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/inner.html", "<!doctype html><html><body>inner</body></html>")
            .MapHtml("/outer.html", "<!doctype html><html><body><iframe id=inner src=\"/inner.html\"></iframe></body></html>")
            .MapHtml("/", """
                <!doctype html><html><body>
                <iframe id=outer src="/outer.html"></iframe>
                <script>
                  window.log = [];
                  var outer = document.getElementById('outer');
                  outer.onload = function () {
                    var inner = outer.contentDocument.getElementById('inner');
                    window.log.push('outer:' + (inner.contentDocument === null ? 'none' : inner.contentDocument.body.textContent));
                  };
                </script>
                </body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("window.log.join('|')")).Should().Be("outer:inner");
        loopback.Page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AFrameDocumentRunsScriptsInItsOwnGlobal()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/inframe.js", _ => LoopbackResponse.Script("window.leakedExternal = true;"))
            .MapHtml(
                "/child.html",
                "<!doctype html><html><body><script>window.leakedInline = true;</script>"
                + "<script src=\"/inframe.js\"></script><p id=inner>child</p></body></html>")
            .MapHtml("/", """
                <!doctype html><html><body>
                <iframe id=f src="/child.html"></iframe>
                </body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<bool>("typeof window.leakedInline === 'undefined'")).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("typeof window.leakedExternal === 'undefined'")).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("frames[0].leakedInline && frames[0].leakedExternal")).Should().BeTrue();
        loopback.Page.Requests.Should().ContainSingle(r => r.Url.EndsWith("/inframe.js", StringComparison.Ordinal)
            && r.NotFetchedReason == null);
        loopback.Server.Received.Should().Contain(request => request.Path == "/inframe.js");
        loopback.Page.Errors.Should().BeEmpty();

        // And the frame's tree is the frame's: it never reached the page's document.
        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('inner') === null")).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentDocument.getElementById('inner').textContent"))
            .Should().Be("child");
    }

    [Test]
    public async Task ASrcdocFramesScriptDoesNotReplaceThePagesOwnDocument()
    {
        // The regression this pins: srcdoc needs no fetch, so nothing gated it — the frame's script ran on
        // the page's Window and the srcdoc markup replaced the page's own tree, with nothing recorded.
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", """
                <!doctype html><html><body>
                <iframe id=f srcdoc="&lt;script&gt;window.leaked = 'yes'; document.title = 'set-by-frame';&lt;/script&gt;&lt;p id=inner&gt;hi&lt;/p&gt;"></iframe>
                </body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<bool>("typeof window.leaked === 'undefined'")).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<string>("document.title")).Should().BeEmpty();
        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('inner') === null")).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('f') !== null")).Should().BeTrue();

        (await loopback.Page.EvaluateAsync<string>("frames[0].leaked")).Should().Be("yes");
        (await loopback.Page.EvaluateAsync<string>("frames[0].document.title")).Should().Be("set-by-frame");

        // A srcdoc document is the frame's own, and it inherits the page's URL — so it is same origin and
        // readable, with its own script running in that document.
        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentDocument.getElementById('inner').textContent"))
            .Should().Be("hi");
    }

    [Test]
    public async Task AnAboutBlankFrameGetsAnEmptyDocumentAndNoRequest()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", """
                <!doctype html><html><body>
                <iframe id=f src="about:blank"></iframe>
                </body></html>
                """));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('f').contentDocument !== null"))
            .Should().BeTrue();
        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentDocument.body.innerHTML")).Should().BeEmpty();

        loopback.Page.Errors.Should().BeEmpty();
        loopback.Page.Requests.Should().NotContain(r => r.Url.Contains("about:blank", StringComparison.Ordinal));
    }

    [Test]
    public async Task AFrameServedXmlGetsAnXmlDocument()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/dummy.xml", _ => LoopbackResponse.Bytes("<foo>Dummy XML document</foo>", "text/xml"))
            .MapHtml("/", "<!doctype html><html><body><iframe id=f src=\"/dummy.xml\"></iframe></body></html>"));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        // https://html.spec.whatwg.org/multipage/document-lifecycle.html#read-xml — a document whose content
        // type is an XML MIME type is parsed by the XML parser. Without the former XML integration's factory registered
        // the response came back as an *HTML* document with the text inside an <html><body> skeleton, so the
        // root element was HTML and every XML rule a page then asked about was the wrong document's.
        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentDocument.documentElement.tagName")).Should().Be("foo");

        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentDocument.contentType")).Should().Be("text/xml");

        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentDocument.documentElement.textContent"))
            .Should().Be("Dummy XML document");

        loopback.Page.Errors.Should().BeEmpty();
    }

    // The navigation half of the same rule used to be the opposite assertion — a top-level XML response was
    // refused before any parser saw it, so a frame and `Page.NavigateAsync` disagreed about one sequence of
    // bytes. Both read XML now; Parsing/XmlDocumentLoadTests is where that half lives.


    [Test]
    public async Task AFrameHasAWindowOfItsOwnOnItsOwnRealm()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child.html", "<!doctype html><html><body><p id=inner>child</p></body></html>")
            .MapHtml("/", "<!doctype html><html><body><iframe id=f name=side src=\"/child.html\"></iframe></body></html>"));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        // A window of its own — the property the corpus tests, and the reason a frame gets an object at all.
        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('f').contentWindow !== window"))
            .Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>(
            "document.getElementById('f').contentWindow === document.getElementById('f').contentWindow"))
            .Should().BeTrue("a frame answers the same window every time");

        // Its document, and the same object `contentDocument` answers.
        (await loopback.Page.EvaluateAsync<bool>(
            "document.getElementById('f').contentWindow.document === document.getElementById('f').contentDocument"))
            .Should().BeTrue();
        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentWindow.document.getElementById('inner').textContent"))
            .Should().Be("child");

        // The three names that mean "this window", and the two that mean "the one above".
        (await loopback.Page.EvaluateAsync<bool>(
            "var w = document.getElementById('f').contentWindow; w.window === w && w.self === w && w.frames === w"))
            .Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>(
            "var w = document.getElementById('f').contentWindow; w.parent === window && w.top === window"))
            .Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>(
            "document.getElementById('f').contentWindow.frameElement === document.getElementById('f')"))
            .Should().BeTrue();

        // Indexed and named access on the page's own window reach the same object.
        (await loopback.Page.EvaluateAsync<bool>("frames[0] === document.getElementById('f').contentWindow"))
            .Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("window.side === document.getElementById('f').contentWindow"))
            .Should().BeTrue("HTML answers a named frame's window, not its element");
        (await loopback.Page.EvaluateAsync<double>("window.length")).Should().Be(1);
        (await loopback.Page.EvaluateAsync<bool>("frames[1] === undefined")).Should().BeTrue();
    }

    [Test]
    public async Task AFrameDocumentHasThatWindowAsItsDefaultView()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child.html", "<!doctype html><html><body>child</body></html>")
            .MapHtml("/", "<!doctype html><html><body><iframe id=f src=\"/child.html\"></iframe></body></html>"));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<bool>(
            "document.getElementById('f').contentDocument.defaultView === document.getElementById('f').contentWindow"))
            .Should().BeTrue();

        // What a large part of the DOM corpus reaches `defaultView` for: a constructor to compare a refusal
        // against. Its constructor now belongs to the child document's realm.
        (await loopback.Page.EvaluateAsync<bool>(
            "document.getElementById('f').contentDocument.defaultView.DOMException !== DOMException"))
            .Should().BeTrue();
    }

    [Test]
    public async Task AFramesLocationReadsItsOwnUrlAndRefusesUnsupportedComponentWrites()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/child.html", """
                <!doctype html><html><body><p id="h">child</p>
                <script>window.addEventListener('load', () => window.targetAtLoad = document.querySelector(':target'));</script>
                </body></html>
                """)
            .MapHtml("/", "<!doctype html><html><body><iframe id=f src=\"/child.html?q=1#h\"></iframe></body></html>"));

        await loopback.Page.NavigateAsync(loopback.Url("/"));
        (await loopback.Page.EvaluateAsync<bool>(
            "document.getElementById('f').contentWindow.targetAtLoad === document.getElementById('f').contentDocument.getElementById('h')"))
            .Should().BeTrue();

        // The frame's URL, not the page's — the reason `location` is shadowed rather than inherited.
        (await loopback.Page.EvaluateAsync<bool>(
            "document.getElementById('f').contentWindow.location.href.indexOf('/child.html') !== -1"))
            .Should().BeTrue();
        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentWindow.location.pathname")).Should().Be("/child.html");
        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentWindow.location.search")).Should().Be("?q=1");
        (await loopback.Page.EvaluateAsync<string>(
            "document.getElementById('f').contentWindow.location.hash")).Should().Be("#h");
        (await loopback.Page.EvaluateAsync<bool>(
            "document.getElementById('f').contentWindow.location.href !== location.href")).Should().BeTrue();

        // Fetch strips a fragment before the HTTP request, but the nested document keeps it as its URL.
        // HTML selects one indicated element from the document tree: duplicate IDs and the shadow tree do
        // not make extra targets merely because each candidate has the same owner document and ID.
        (await loopback.Page.EvaluateAsync<bool>(
            "var d = document.getElementById('f').contentDocument; "
            + "var target = d.getElementById('h'); "
            + "var duplicate = d.body.appendChild(target.cloneNode()); "
            + "var host = d.body.appendChild(d.createElement('div')); "
            + "var shadowTarget = host.attachShadow({ mode: 'open' }).appendChild(target.cloneNode()); "
            + "target.matches(':target') && !duplicate.matches(':target') && !shadowTarget.matches(':target') "
            + "&& d.querySelector(':target') === target "
            + "&& d.querySelectorAll(':target').length === 1 "
            + "&& !target.cloneNode().matches(':target') "
            + "&& !d.createDocumentFragment().appendChild(target.cloneNode()).matches(':target')"))
            .Should().BeTrue();

        // Component setters remain unsupported; href, assign and replace use the frame navigation path.
        (await loopback.Page.EvaluateAsync<string>(
            "(function () { try { document.getElementById('f').contentWindow.location.pathname = '/other'; return 'no throw'; } "
            + "catch (e) { return e.constructor.name; } })()"))
            .Should().Be("TypeError");
    }

    [TestCase("/child.html", "#requested")]
    [TestCase("/child.html#redirected", "#redirected")]
    [TestCase("/child.html#", "#")]
    public async Task AFrameDocumentUsesTheRedirectChainsFinalFragment(string location, string expectedSuffix)
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/start", _ => LoopbackResponse.Redirect(302, location))
            .MapHtml("/child.html", "<!doctype html><html><body>child</body></html>")
            .MapHtml("/", "<!doctype html><html><body><iframe id=f src=\"/start#requested\"></iframe></body></html>"));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("document.getElementById('f').contentWindow.location.href"))
            .Should().EndWith(expectedSuffix);
    }

    [Test]
    public async Task TheCustomElementCorpusHelperResolvesWithDistinctFrameConstructors()
    {
        // `create_window_in_test` out of wpt's own `custom-elements/resources/custom-elements-helpers.js`,
        // in the shape that file uses it: a frame made in script, `srcdoc`, and the window read out of
        // `onload`. Thirty-seven `custom-elements/` documents are built on it, and the reason they are in the
        // not-vendored table was that it resolved with nothing. It resolves now — and the last line is why
        // that is not the same as those documents reporting: what they compare across the frame is a
        // *constructor*, and a frame shares the page's realm, so it is the page's constructor. That is the
        // realm half of #3771, and `Dom/divergences.md` records the identity it makes true.
        const string page = """
            <!doctype html><html><body><script>
            window.result = 'pending';
            var f = document.createElement('iframe');
            f.srcdoc = '<p id=inner>frame</p>';
            f.onload = function () {
              var w = f.contentWindow;
              window.result = !w ? 'no window'
                : w.document.getElementById('inner') === null ? 'no document'
                : w.HTMLElement === HTMLElement ? 'same constructor' : 'own constructor';
            };
            document.body.appendChild(f);
            </script></body></html>
            """;

        await using var loopback = await LoopbackPage.CreateAsync(server => server.MapHtml("/", page));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("window.result")).Should().Be("own constructor");
    }

    [Test]
    public async Task ACrossOriginFramesDocumentIsNotReadable()
    {
        using var other = new LoopbackServer();
        other.MapHtml("/other.html", "<!doctype html><html><body><p id=inner>other</p></body></html>");

        await using var loopback = await LoopbackPage.CreateAsync(
            server => server.MapHtml("/", "<!doctype html><html><body><iframe id=f src=\"" + other.Url("/other.html")
                + "\"></iframe></body></html>"),
            context => context.UrlFilter = uri => uri.IsLoopback);

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        // The frame really loaded — the other origin answered it — and the page still may not read it.
        other.Received.Should().Contain(request => request.Path == "/other.html");
        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('f').contentDocument === null"))
            .Should().BeTrue();
    }

    [Test]
    public async Task MaxFrameDocumentsBoundsWhatOneLoadFetches()
    {
        await using var loopback = await LoopbackPage.CreateAsync(
            server => server
                .MapHtml("/a.html", "<!doctype html><html><body>a</body></html>")
                .MapHtml("/b.html", "<!doctype html><html><body>b</body></html>")
                .MapHtml("/", """
                    <!doctype html><html><body>
                    <iframe id=a src="/a.html"></iframe>
                    <iframe id=b src="/b.html"></iframe>
                    </body></html>
                    """),
            configureBrowser: options => options.MaxFrameDocuments = 1);

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('a').contentDocument !== null"))
            .Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('b').contentDocument === null"))
            .Should().BeTrue();

        loopback.Server.Received.Should().NotContain(request => request.Path == "/b.html");
        loopback.Page.Requests.Should().ContainSingle(r => r.Url.EndsWith("/b.html", StringComparison.Ordinal)
            && r.NotFetchedReason != null
            && r.NotFetchedReason.Contains("MaxFrameDocuments", StringComparison.Ordinal));
    }

    [Test]
    public async Task ZeroMaxFrameDocumentsLeavesEveryFrameWithoutADocument()
    {
        await using var loopback = await LoopbackPage.CreateAsync(
            server => server
                .MapHtml("/a.html", "<!doctype html><html><body>a</body></html>")
                .MapHtml("/", "<!doctype html><html><body><iframe id=a src=\"/a.html\"></iframe></body></html>"),
            configureBrowser: options => options.MaxFrameDocuments = 0);

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<bool>("document.getElementById('a').contentDocument === null"))
            .Should().BeTrue();
        loopback.Server.Received.Should().NotContain(request => request.Path == "/a.html");
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/document-sequences.html#create-a-new-child-navigable: a frame has
    /// <c>about:blank</c> from its insertion on, whatever its URL is. A URL that no frame loads leaves it there, and leaves a
    /// later document too.
    /// </summary>
    [Test]
    public async Task AFrameWhoseUrlNoFrameLoadsShowsTheEmptyDocument(
        [Values("javascript:void(0)", "mailto:someone@example.test", "tel:123")] string source, [Values("iframe", "frame")] string kind)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync($$"""
            <!doctype html><body><script>
            const order = [], frame = document.createElement('{{kind}}');
            frame.name = 'h';
            frame.src = '{{source}}';
            frame.onload = () => order.push('frame');
            addEventListener('load', () => order.push('window'));
            document.body.append(frame);
            order.push(frame.contentDocument?.URL, window.h === frame.contentWindow, length);
            </script>
            """);
        (await page.EvaluateAsync<string>("order.join()")).Should().Be("about:blank,true,1,frame,window");
        page.Errors.Should().ContainSingle().Which.Message.Should().Contain(source);

        (await page.EvaluateAsync<bool>($$"""
            (() => {
                const shown = frame.contentDocument;
                frame.src = '{{source}}4';
                return shown !== null && frame.contentDocument === shown && window.h === frame.contentWindow;
            })()
            """)).Should().BeTrue();
        page.Errors.Should().HaveCount(2);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/browsing-the-web.html#attempt-to-populate-the-history-entry's-document:
    /// a navigation that ends in a network error, or in content without a DOM, shows a document of an opaque origin,
    /// and the element hears <c>load</c> as it does for any other document, never <c>error</c>.
    /// </summary>
    [TestCase("/dropped")]
    [TestCase("/never")]
    [TestCase("/picture")]
    [TestCase("http://refused.test/")]
    [TestCase("about:unknown")]
    public async Task AFrameWhoseDocumentCannotBeShownHearsLoadAndHasAnUnreadableDocument(string source)
    {
        await using var loopback = await LoopbackPage.CreateAsync(
            server =>
            {
                server.Map("/dropped", _ => throw new InvalidOperationException("The connection closes without an answer."))
                    .MapHtml("/never", "")
                    .Map("/picture", _ => LoopbackResponse.Bytes("not a picture", "image/png"))
                    .MapHtml("/", FramePage(source));
                server.ResponseDelay = request => request.Path == "/never" ? TimeSpan.FromHours(1) : TimeSpan.Zero;
            },
            // What ends the wait for /never, which is the only thing the limit applies to here.
            configureBrowser: options =>
            {
                if (source == "/never") options.SubresourceTimeout = TimeSpan.FromMilliseconds(250);
            });

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("log.join('|')")).Should().Be("load:f|window");
        (await loopback.Page.EvaluateAsync<bool>("f.contentDocument === null && window.length === 1")).Should().BeTrue();
        loopback.Page.Errors.Should().ContainSingle(error => error.Message.Contains(source, StringComparison.Ordinal));
    }

    [Test]
    public async Task AFailedNavigationReplacesTheFramesDocumentAndTheNextOneLoads()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/dropped", _ => throw new InvalidOperationException("The connection closes without an answer."))
            .MapHtml("/", FramePage("/child"))
            .MapHtml("/child", "<!doctype html><title>child</title>")
            .MapHtml("/next", "<!doctype html><title>next</title>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        await loopback.Page.EvaluateAsync("f.contentWindow.location.replace('/dropped')");
        (await loopback.Page.WaitForAsync("log.length === 3", TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<bool>("f.contentDocument === null")).Should().BeTrue();

        await loopback.Page.EvaluateAsync("f.src = '/next'");
        (await loopback.Page.WaitForAsync("log.length === 4", TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await loopback.Page.EvaluateAsync<string>("f.contentDocument.title")).Should().Be("next");
        (await loopback.Page.EvaluateAsync<string>("log.join('|')")).Should().Be("load:f|window|load:f|load:f");
        loopback.Page.Errors.Should().ContainSingle();
    }

    /// <summary>An error status is an answer: the frame shows the document that came with it.</summary>
    [Test]
    public async Task AFrameShowsTheDocumentOfAnErrorStatus()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server.MapHtml("/", FramePage("/missing.html")));

        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("log.join('|')")).Should().Be("load:f|window");
        (await loopback.Page.EvaluateAsync<string>("f.contentDocument.querySelector('p').textContent")).Should().Be("/missing.html");
        loopback.Page.Requests.Should().ContainSingle(request => request.Url.EndsWith("/missing.html", StringComparison.Ordinal) && request.Status == 404);
        loopback.Page.Errors.Should().BeEmpty();
    }

    /// <summary>A URL whose scheme is not a fetch scheme is for other software, so the frame stays as it is.</summary>
    [Test]
    public async Task AUrlForOtherSoftwareLeavesTheFrameAsItIs()
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", FramePage("/child"))
            .MapHtml("/child", "<!doctype html><title>child</title>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        await loopback.Page.EvaluateAsync("f.contentWindow.location.href = 'mailto:someone@example.test'");
        (await loopback.Page.WaitForIdleAsync(TestBudgets.WedgeCeiling)).Should().BeTrue();

        (await loopback.Page.EvaluateAsync<string>("f.contentDocument.title")).Should().Be("child");
        (await loopback.Page.EvaluateAsync<string>("log.join('|')")).Should().Be("load:f|window");
        loopback.Page.Errors.Should().ContainSingle(error => error.Message.Contains("mailto:", StringComparison.Ordinal));
    }

    [Test]
    public async Task ReloadingASrcdocFrameLoadsItsMarkupAgain()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<iframe id=f srcdoc='<title>inline</title>'></iframe>");

        await page.EvaluateAsync("loads = 0; f.onload = () => loads++; first = f.contentDocument; f.contentWindow.location.reload()");
        (await page.WaitForAsync("loads === 1", TestBudgets.WedgeCeiling)).Should().BeTrue();

        (await page.EvaluateAsync<bool>("f.contentDocument !== first && f.contentDocument.title === 'inline'")).Should().BeTrue();
        page.Errors.Should().BeEmpty();
    }

    /// <summary>The page navigates the frame again while the first answer is awaited: the first is not shown when it comes.</summary>
    [TestCase(false)]
    [TestCase(true)]
    public async Task ANavigationOvertakenByANewerOneIsNotShown(bool answers)
    {
        var older = new ResponseHold();
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .MapHtml("/", """
                <!doctype html>
                <script>
                var loads = 0;
                setTimeout(() => { f.onload = () => loads++; f.src = '/newer'; release(); }, 0);
                function release() {
                    if (f.contentDocument?.title === 'newer') fetch('/release');
                    else setTimeout(release, 0);
                }
                </script>
                <iframe id=f src=/older></iframe>
                """)
            .MapHtml("/newer", "<!doctype html><title>newer</title>")
            .Map("/release", _ =>
            {
                if (answers) older.Release();
                else older.Drop();
                return LoopbackResponse.Text("released");
            })
            .Map("/older", _ => LoopbackResponse.Html("<!doctype html><title>older</title>").HeldBy(older, headers: true)));

        await loopback.Page.NavigateAsync(loopback.Url("/"), new NavigationOptions { Timeout = TestBudgets.WedgeCeiling });
        // The page has loaded without the first answer, which is of no use to it any more.
        (await loopback.Page.WaitForNetworkIdleAsync(TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await loopback.Page.WaitForIdleAsync(TestBudgets.WedgeCeiling)).Should().BeTrue();

        loopback.Server.Received.Should().Contain(request => request.Path == "/release");
        (await loopback.Page.EvaluateAsync<string>("f.contentDocument.title")).Should().Be("newer");
        (await loopback.Page.EvaluateAsync<int>("loads")).Should().Be(1);
    }

    // The parser finds the shadow roots of its step together, and the load of a frame in one of them finds more.
    [TestCaseSource(nameof(DeclarativeShadowRootsWithFrames))]
    public async Task AFrameInADeclarativeShadowRootLoads(string markup, string documents)
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server.MapHtml("/", markup));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("""
            const framesOf = root => [...root.querySelectorAll('*')].flatMap(e =>
                e.localName === 'iframe' ? [e.contentDocument] : e.shadowRoot ? framesOf(e.shadowRoot) : []);
            const read = root => framesOf(root).map(d => `${d.querySelector('p').textContent}(${read(d)})`).join();
            read(document)
            """)).Should().Be(documents);
        loopback.Page.Errors.Should().BeEmpty();
    }

    private static IEnumerable<TestCaseData> DeclarativeShadowRootsWithFrames()
    {
        yield return new TestCaseData(InShadowRoot("<p>1"), "1()").SetArgDisplayNames("in the page");
        yield return new TestCaseData(Frame("<p>1" + InShadowRoot("<p>2")), "1(2())").SetArgDisplayNames("in a frame");
        yield return new TestCaseData(InShadowRoot("<p>1" + InShadowRoot("<p>3")) + InShadowRoot("<p>2"), "1(3()),2()")
            .SetArgDisplayNames("two, and the frame of the first adds a third");

        static string InShadowRoot(string markup) => $"<div><template shadowrootmode=open>{Frame(markup)}</template></div>";
        static string Frame(string markup) => $"<iframe srcdoc=\"{System.Net.WebUtility.HtmlEncode(markup)}\"></iframe>";
    }

    // Each script names the frames before it that have their document. In the second half the parser stops at a script between
    // the host and its shadow root, so the root comes in a later step than the element it belongs to.
    [TestCase("<div><root><1></root></div><div><root><2></root></div>", "1(),2(1)")]
    [TestCase("<1><div><root><2></root></div><3>", "1(),2(1),3(1,2)")]
    [TestCase("<1><div><root><2></root><3></div><div><root><4></root></div>", "1(),2(1),3(1,2),4(1,2,3)")]
    [TestCase("<div><stop><root><1></root></div>", "1()")]
    [TestCase("<div><stop><root><1></root></div><2>", "1(),2(1)")]
    [TestCase("<div><div><stop><root><1></root></div><root><2></root></div>", "1(),2(1)")]
    [TestCase("<div><stop><root><1></root></div><div><root><2></root></div><3>", "1(),2(1),3(1,2)")]
    // The light child comes first, although the root comes first in the shadow-including tree order.
    [TestCase("<div><1><root><2></root></div>", "1(),2(1)")]
    [TestCase("<div><1><root><2></root><3></div><4>", "1(),2(1),3(1,2),4(1,2,3)")]
    [TestCase("<div><root><div><1><root><2></root><3></div></root><4></div><5>", "1(),2(1),3(1,2),4(1,2,3),5(1,2,3,4)")]
    [TestCase("<div><1><stop><2><root><3></root><4></div>", "1(),2(1),3(1,2),4(1,2,3)")]
    // The parser moves the second frame in front of the table, after the first one is in.
    [TestCase("<table><tr><td><1></td></tr><2></table>", "1(),2(1)")]
    public async Task FramesInsideAndOutsideOfDeclarativeShadowRootsRunInTheOrderOfTheParser(string layout, string expected)
    {
        var body = WithFrames(layout);
        await using var loopback = await LoopbackPage.CreateAsync(server => server.MapHtml("/", $$"""
            <!doctype html>
            <script>
            var ran = [], loaded = [];
            const framesIn = root => [...root.querySelectorAll('*')].flatMap(e =>
                e.localName === 'iframe' ? [e] : e.shadowRoot ? framesIn(e.shadowRoot) : []);
            function run(n) {
                ran.push(`${n}(${framesIn(document).filter(f => f.title < n)
                    .map(f => f.contentDocument?.querySelector('p')?.textContent).sort()})`);
            }
            </script>
            {{body}}
            """));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("ran.join()")).Should().Be(expected);
        (await loopback.Page.EvaluateAsync<string>("loaded.join()")).Should().Be(string.Join(',', Enumerable.Range(1, expected.Count(c => c == '('))));
        loopback.Page.Errors.Should().BeEmpty();
    }

    // Markup from a script is parsed apart and comes in as a whole, so the tree order counts: a root is before the children of
    // its host.
    [TestCase("q.setHTMLUnsafe(markup)", "<div><root><1></root><2></div><3>", "1,2,3")]
    [TestCase("q.setHTMLUnsafe(markup)", "<div><2><root><1></root></div><3>", "1,2,3")]
    [TestCase("q.setHTMLUnsafe(markup)", "<1><div><root><div><root><2></root><3></div></root><4></div><5>", "1,2,3,4,5")]
    [TestCase("q.attachShadow({ mode: 'open' }).setHTMLUnsafe(markup)", "<div><root><1></root><2></div><3>", "1,2,3")]
    [TestCase("const o = document.createElement('div'); o.setHTMLUnsafe(markup); ran.push('in'); q.append(o)", "<div><root><1></root><2></div><3>", "in,1,2,3")]
    public async Task FramesInMarkupFromAScriptRunInTreeOrder(string insert, string layout, string expected)
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server.MapHtml("/", "<!doctype html><div id=q></div>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>($$"""
            (() => {
                globalThis.ran = []; globalThis.loaded = []; globalThis.run = n => ran.push(n);
                const q = document.getElementById('q'), markup = `{{WithFrames(layout)}}`;
                {{insert}};
                return ran.join();
            })()
            """)).Should().Be(expected);
        await loopback.Page.WaitForIdleAsync(TestBudgets.WedgeCeiling);
        (await loopback.Page.EvaluateAsync<string>("loaded.join()")).Should().Be(expected.Replace("in,", ""));
        loopback.Page.Errors.Should().BeEmpty();
    }

    /// <summary>Writes the frames, shadow roots and scripts of a layout out. A frame calls <c>run</c> and is in <c>loaded</c> later.</summary>
    private static string WithFrames(string layout)
        => System.Text.RegularExpressions.Regex.Replace(layout, @"<(\d)>",
                "<iframe title=$1 onload='loaded.push($1)' srcdoc='<p>$1</p><script>parent.run($1)</script>'></iframe>")
            .Replace("<root>", "<template shadowrootmode=open>").Replace("</root>", "</template>").Replace("<stop>", "<script>0</script>");

    [TestCase("")]
    [TestCase("<script>0</script>")]
    public async Task AStyleSheetInAShadowRootAtTheEndOfThePageApplies(string between)
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/sheet.css", _ => LoopbackResponse.Css("p { color: rgb(1, 2, 3) }"))
            .MapHtml("/", "<!doctype html><script>var heard = []; onload = () => heard.push('window')</script><div id=host>" + between
                + "<template shadowrootmode=open><p>a</p><link rel=stylesheet href=/sheet.css onload=\"heard.push('sheet')\"></template></div>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        (await loopback.Page.EvaluateAsync<string>("heard.join() + ' ' + getComputedStyle(host.shadowRoot.querySelector('p')).color"))
            .Should().Be("sheet,window rgb(1, 2, 3)");
        loopback.Page.Errors.Should().BeEmpty();
    }

    /// <summary>A page that records the <c>load</c> and <c>error</c> its frame hears, and its own <c>load</c>.</summary>
    private static string FramePage(string source) => $"""
        <!doctype html>
        <script>
        var log = [];
        for (const type of ['load', 'error']) document.addEventListener(type, e => log.push(type + ':' + e.target.id), true);
        addEventListener('load', () => log.push('window'));
        </script>
        <iframe id=f src="{source}"></iframe>
        """;
}
