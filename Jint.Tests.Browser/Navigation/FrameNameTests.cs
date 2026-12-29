namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The <a href="https://html.spec.whatwg.org/multipage/document-sequences.html#navigable-target-names">target name</a> of a
/// frame: its <c>name</c> attribute when it enters the document, and from then on what
/// <a href="https://html.spec.whatwg.org/multipage/nav-history-apis.html#dom-name"><c>window.name</c></a> says.
/// </summary>
public sealed class FrameNameTests
{
    [TestCase("iframe")]
    [TestCase("frame")]
    public async Task AFrameIsFoundByTheNameThatItsScriptGivesIt(string kind)
    {
        (await RunAsync($"""
            const frame = document.createElement('{kind}');
            frame.name = 'old';
            const read = () => [window.old === frame.contentWindow, window.fresh === frame.contentWindow, frames.fresh === frame.contentWindow, 'old' in window, 'fresh' in window].join('/');
            document.body.append(frame);
            heard.push(read(), frame.contentWindow.name);
            const script = frame.contentDocument.createElement('script');
            script.textContent = "name = 'fresh'; top.seen = window.name";
            frame.contentDocument.body.append(script);
            heard.push(read(), frame.contentWindow.name, window.seen, frame.name, frame.getAttribute('name'));
            """)).Should().Be("true/false/false/true/false,old,false/true/true/false/true,fresh,fresh,old,old");
    }

    [Test]
    public async Task ALaterChangeOfTheAttributeRenamesNothing()
    {
        (await RunAsync("""
            const frame = document.createElement('iframe');
            document.body.append(frame);
            heard.push(JSON.stringify(frame.contentWindow.name));
            frame.name = 'late';
            heard.push(JSON.stringify(frame.contentWindow.name), 'late' in window);
            // Its next window takes the name of the attribute.
            document.body.prepend(frame);
            heard.push(frame.contentWindow.name, window.late === frame.contentWindow);
            """)).Should().Be("\"\",\"\",false,late,true");
    }

    /// <summary>
    /// HTML clears the name when a top-level window goes to another origin. A frame keeps it: "navigable's parent is null" is
    /// the first condition in https://html.spec.whatwg.org/multipage/browsing-the-web.html#finalize-a-cross-document-navigation.
    /// </summary>
    [Test]
    public async Task TheNameOutlivesANavigation()
    {
        (await RunAsync("""
            const frame = document.createElement('iframe');
            document.body.append(frame);
            const first = frame.contentWindow;
            first.name = 'kept';
            frame.srcdoc = 'second';
            heard.push(frame.contentWindow !== first, frame.contentWindow.name, window.kept === frame.contentWindow, JSON.stringify(first.name));
            // An opaque origin, whose window script cannot reach, and back.
            frame.sandbox = 'allow-scripts';
            frame.srcdoc = 'third';
            heard.push(frame.contentWindow, window.kept === frame);
            frame.removeAttribute('sandbox');
            frame.srcdoc = 'fourth';
            heard.push(frame.contentWindow.name, window.kept === frame.contentWindow);
            """)).Should().Be("true,kept,true,\"\",,true,kept,true");
    }

    /// <summary>What <c>html/browsers/the-window-object/name-attribute.window.js</c> of the web-platform tests asks.</summary>
    [Test]
    public async Task TheWindowOfARemovedFrameHasNoName()
    {
        (await RunAsync("""
            const frame = document.createElement('iframe');
            frame.setAttribute('name', 'A');
            document.body.append(frame);
            const view = frame.contentWindow;
            view.name = 'B';
            heard.push(frame.getAttribute('name'), view.name);
            frame.remove();
            heard.push(JSON.stringify(view.name), 'B' in window);
            view.name = 'B';
            heard.push(JSON.stringify(view.name), frame.getAttribute('name'), 'B' in window);
            """)).Should().Be("A,B,\"\",false,\"\",A,false");
    }

    [Test]
    public async Task TheFirstInTreeOrderOfSeveralFramesIsFound()
    {
        (await RunAsync("""
            const frames = ['a', 'b', 'c'].map(name => Object.assign(document.createElement('iframe'), { name }));
            // The last one made stands first.
            for (const frame of frames) document.body.prepend(frame);
            for (const frame of frames) frame.contentWindow.name = 'same';
            heard.push(window.same === frames[2].contentWindow);
            frames[2].contentWindow.name = 'other';
            heard.push(window.same === frames[1].contentWindow, window.other === frames[2].contentWindow);
            frames[1].remove();
            heard.push(window.same === frames[0].contentWindow);
            """)).Should().Be("true,true,true,true");
    }

    /// <summary>
    /// A frame over the limit of the host has no window to keep a name on, so its attribute is its name for as long as it is
    /// in the document, and the element is the answer.
    /// </summary>
    [Test]
    public async Task TheNameOfAFrameOverTheLimitAnswersItsElement()
    {
        await using var browser = new global::Jint.Browser.Browser(new global::Jint.Browser.BrowserOptions { MaxFrameDocuments = 1 });
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<iframe name=both></iframe><iframe name=both></iframe><iframe name=only></iframe>");
        (await page.EvaluateAsync<string>("""
            (() => {
                const heard = [], [first, second, third] = document.querySelectorAll('iframe');
                heard.push(window.only === third, 'only' in window, window.both === first.contentWindow, length);
                document.body.prepend(second);
                heard.push(window.both === second);
                third.name = 'renamed';
                heard.push(window.renamed === third, 'only' in window);
                third.remove();
                heard.push('renamed' in window);
                document.body.append(third);
                heard.push(window.renamed === third);
                document.body.appendChild(document.createElement('div')).attachShadow({ mode: 'open' }).append(third);
                heard.push('renamed' in window);
                return heard.join();
            })()
            """)).Should().Be("true,true,true,1,true,true,false,false,true,false");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AFrameInAShadowTreeHasANameThatTheWindowDoesNotFind()
    {
        (await RunAsync("""
            const root = document.body.appendChild(document.createElement('div')).attachShadow({ mode: 'open' });
            root.innerHTML = '<iframe name=inside></iframe>';
            const view = root.firstChild.contentWindow;
            heard.push(view.name, 'inside' in window);
            view.name = 'renamed';
            heard.push(view.name, 'renamed' in window);
            """)).Should().Be("inside,false,renamed,false");
    }

    [Test]
    public async Task AnyValueBecomesAString()
    {
        (await RunAsync("""
            const view = document.body.appendChild(document.createElement('iframe')).contentWindow;
            for (const value of [1, null, undefined, { toString: () => 'text' }]) { view.name = value; heard.push(view.name); }
            try { view.name = Symbol('x'); } catch (e) { heard.push(e.name, view.name); }
            """)).Should().Be("1,null,undefined,text,TypeError,text");
    }

    /// <summary>
    /// Frames that one step of the parser inserts load one after the other. The name of one that waits loads it in the
    /// middle of the script that asks, and another name does not.
    /// </summary>
    [Test]
    public async Task OnlyTheNameOfAFrameThatWaitsLoadsItEarly()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <!doctype html><script>heard = []</script>
            <iframe srcdoc="<script>
                const heard = parent.heard;
                heard.push(typeof missing, typeof second, parent.missing, 'missing' in parent);
                heard.push('asks'); heard.push(parent.second.name);
                </script>"></iframe>
            <iframe name=second srcdoc="<script>parent.heard.push('second runs')</script>"></iframe>
            """);
        (await page.EvaluateAsync<string>("heard.join()"))
            .Should().Be("undefined,undefined,,false,asks,second runs,second");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AFrameThatWaitsInAShadowTreeIsNotLoadedEarlyForItsName()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""<!doctype html><div></div><script>heard = []</script>""");
        await page.EvaluateAsync("""
            document.querySelector('div').attachShadow({ mode: 'open' }).innerHTML =
                `<iframe srcdoc="<script>parent.heard.push(typeof parent.inside, 'asked')</script>"></iframe>
                <iframe name=inside srcdoc="<script>parent.heard.push('inside runs')</script>"></iframe>`;
            """);
        (await page.EvaluateAsync<string>("heard.join()")).Should().Be("undefined,asked,inside runs");
        page.Errors.Should().BeEmpty();
    }

    private static async Task<string?> RunAsync(string script)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><body></body>");
        var result = await page.EvaluateAsync<string>($$"""
            (() => {
                const heard = [];
                {{script}}
                return heard.join();
            })()
            """);
        page.Errors.Should().BeEmpty();
        return result;
    }
}
