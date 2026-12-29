namespace Jint.Tests.Browser.Navigation;

/// <summary>
/// The events that a load, a move in the history and an unload fire at a window are objects of
/// <a href="https://html.spec.whatwg.org/multipage/nav-history-apis.html#nav-traversal-apis">interfaces of their own</a>, with
/// their members on the prototype, as the ones that a page constructs.
/// </summary>
public sealed class WindowEventInterfaceTests
{
    // Kept in the session storage, because the document that hears `pagehide` is gone afterwards.
    private const string Listen = """
        <script>
            const hear = (type, name, ...members) => addEventListener(type, e => {
                const heard = [type, e instanceof window[name], e.constructor === window[name], e.isTrusted, e.bubbles, e.cancelable,
                    ...members.map(member => !Object.hasOwn(e, member) && member in window[name].prototype && JSON.stringify(e[member]))];
                top.sessionStorage.setItem('heard', (top.sessionStorage.getItem('heard') ?? '') + heard.join() + ' ');
            });
            hear('popstate', 'PopStateEvent', 'state', 'hasUAVisualTransition');
            hear('hashchange', 'HashChangeEvent', 'oldURL', 'newURL');
            hear('pageshow', 'PageTransitionEvent', 'persisted');
            hear('pagehide', 'PageTransitionEvent', 'persisted');
            hear('beforeunload', 'BeforeUnloadEvent', 'returnValue');
        </script>
        """;

    [Test]
    public async Task AMoveInTheHistoryFiresPopStateAndHashChange()
    {
        await using var fixture = await CreateAsync(Listen);
        await fixture.Page.EvaluateAsync("history.replaceState({ n: 1 }, ''); sessionStorage.removeItem('heard'); location.hash = 'x'");
        (await fixture.Page.WaitForAsync("(sessionStorage.getItem('heard') ?? '').includes('hashchange')", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        var url = fixture.Url("/");
        (await HeardAsync(fixture)).Should().Contain($"hashchange,true,true,true,false,false,\"{url}\",\"{url}#x\"");

        await fixture.Page.EvaluateAsync("sessionStorage.removeItem('heard'); history.back()");
        (await fixture.Page.WaitForAsync("(sessionStorage.getItem('heard') ?? '').includes('hashchange')", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        (await HeardAsync(fixture)).Should().Be(
            $"popstate,true,true,true,false,false,{{\"n\":1}},false hashchange,true,true,true,false,false,\"{url}#x\",\"{url}\"");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // `bubbles` and `cancelable` are true for a page transition, and HTML says that it is for historical reasons only.
    [Test]
    public async Task ALoadAndAnUnloadFirePageTransitionsAndBeforeUnload()
    {
        await using var fixture = await CreateAsync(Listen);
        (await HeardAsync(fixture)).Should().Be("pageshow,true,true,true,true,true,false");

        await fixture.Page.NavigateAsync(fixture.Url("/next"));
        (await HeardAsync(fixture)).Should().Be(
            "pageshow,true,true,true,true,true,false beforeunload,true,true,true,false,true,\"\" pagehide,true,true,true,true,true,false");
    }

    [Test]
    public async Task TheWindowOfAFrameHearsAnEventOfItsOwn()
    {
        await using var fixture = await CreateAsync($"<iframe srcdoc=\"{Listen.Replace("\"", "&quot;", StringComparison.Ordinal)}\"></iframe>");
        (await HeardAsync(fixture)).Should().Be("pageshow,true,true,true,true,true,false");
    }

    // A value that is no string becomes one, so each of these asks to stay on the page.
    [TestCase("e.returnValue = 'stay'", false)]
    [TestCase("e.returnValue = true", false)]
    [TestCase("e.returnValue = ''", true)]
    public async Task TheReturnValueOfBeforeUnloadKeepsThePage(string listener, bool leaves)
    {
        await using var fixture = await CreateAsync($"<script>addEventListener('beforeunload', e => {{ {listener}; }});</script>");

        var navigate = () => fixture.Page.NavigateAsync(
            fixture.Url("/next"), new global::Jint.Browser.NavigationOptions { AllowCancel = true });
        if (leaves) await navigate();
        else (await navigate.Should().ThrowAsync<global::Jint.Browser.NavigationFailedException>()).WithMessage("*beforeunload*");
    }

    // The handler returns a `DOMString?`, so every value but null and undefined becomes a string.
    [TestCase("() => ({ toString: () => 'stay' })", "true,stay")]
    [TestCase("() => false", "true,false")]
    [TestCase("() => ''", "true,")]
    [TestCase("() => null", "false,")]
    [TestCase("() => undefined", "false,")]
    [TestCase("e => { e.returnValue = 'own'; return 'other'; }", "true,own")]
    [TestCase("e => { e.returnValue = 'own'; }", "false,own")]
    public async Task TheResultOfTheBeforeUnloadHandlerBecomesTheReturnValue(string handler, string expected)
    {
        await using var fixture = await CreateAsync("<p>x");
        (await fixture.Page.EvaluateAsync<string>($$"""
            const event = document.createEvent('BeforeUnloadEvent');
            event.initEvent('beforeunload', false, true);
            onbeforeunload = {{handler}};
            dispatchEvent(event);
            onbeforeunload = null;
            [event.defaultPrevented, event.returnValue].join()
            """)).Should().Be(expected);
        fixture.Page.Errors.Should().BeEmpty();
    }

    // Its result is a string here too, which is never the `false` that cancels, and only a BeforeUnloadEvent takes it.
    [Test]
    public async Task TheBeforeUnloadHandlerCannotCancelAnotherEvent()
    {
        await using var fixture = await CreateAsync("<p>x");
        (await fixture.Page.EvaluateAsync<string>("""
            const heard = [];
            const dispatch = value => {
                onbeforeunload = () => value;
                heard.push(dispatchEvent(new CustomEvent('beforeunload', { cancelable: true })));
            };
            dispatch(false);
            dispatch({ toString() { heard.push('toString'); return 'stay'; } });
            onbeforeunload = null;
            heard.join()
            """)).Should().Be("true,toString,true");
        fixture.Page.Errors.Should().BeEmpty();
    }

    // The legacy target override flag of https://dom.spec.whatwg.org/#concept-event-dispatch, which HTML sets for four events.
    [Test]
    public async Task ALoadAndAnUnloadNameTheDocumentAsTheTarget()
    {
        const string ListenForTargets = """
            <script>
                for (const type of ['load', 'pageshow', 'popstate', 'hashchange', 'beforeunload', 'pagehide', 'unload']) addEventListener(type, e => {
                    const target = e.target === document ? 'document' : e.target === window ? 'window' : 'other';
                    const path = e.composedPath();
                    const rest = e.srcElement === e.target && e.currentTarget === window && path.length === 1 && path[0] === window;
                    top.sessionStorage.setItem('heard', `${top.sessionStorage.getItem('heard') ?? ''}${self === top ? '' : 'frame '}${type}:${target}:${rest}\n`);
                });
            </script>
            """;
        await using var fixture = await CreateAsync(ListenForTargets + $"<iframe srcdoc=\"{System.Net.WebUtility.HtmlEncode(ListenForTargets)}\"></iframe>");
        await fixture.Page.EvaluateAsync("history.pushState(null, '', '#x'); history.back()");
        (await fixture.Page.WaitForAsync("sessionStorage.getItem('heard').includes('hashchange')", Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();
        await fixture.Page.NavigateAsync(fixture.Url("/next"));

        (await HeardAsync(fixture))!.Split('\n').Should().Equal(
            "frame load:document:true", "frame pageshow:document:true", "load:document:true", "pageshow:document:true",
            "popstate:window:true", "hashchange:window:true",
            "beforeunload:window:true", "pagehide:document:true", "unload:document:true");
    }

    // Only the event that HTML fires at the window has the document as its target. `this` is the window all the same.
    [Test]
    public async Task ALoadOfAnElementAndOneThatAScriptDispatchesKeepTheirTarget([Values(false, true)] bool frame)
    {
        const string Markup = """
            <body onload="hear('body', event, this)"><script>
                const heard = [];
                const hear = (listener, e, self) => heard.push([listener, e.target === document ? 'document' : e.target === window ? 'window' : e.target.localName,
                    self === e.currentTarget, self === (e.target.localName ? e.target : window), e.composedPath()[0] === self].join(' '));
                addEventListener('load', function (e) { hear('window', e, this); });
            </script>
            <img src="data:image/gif;base64,R0lGODlhAQABAAAAACw=" onload="hear('img', event, this)">
            <iframe onload="hear('iframe', event, this)"></iframe>
            <script src="data:text/javascript,0" onload="hear('script', event, this)"></script>
            """;
        await using var fixture = await CreateAsync(frame ? $"<iframe srcdoc=\"{System.Net.WebUtility.HtmlEncode(Markup)}\"></iframe>" : Markup);
        var window = frame ? "frames[0]" : "window";
        (await fixture.Page.EvaluateAsync<string>($"{window}.eval('heard.sort().join()')")).Should().Be(
            "body document true true true,iframe iframe true true true,img img true true true,script script true true true,window document true true true");

        (await fixture.Page.EvaluateAsync<string>($"{window}.eval(`heard.length = 0; dispatchEvent(new Event('load')); heard.sort().join()`)"))
            .Should().Be("body window true true true,window window true true true");
        fixture.Page.Errors.Should().BeEmpty();
    }

    private static async Task<LoopbackPage> CreateAsync(string markup)
    {
        var fixture = await LoopbackPage.CreateAsync(server => server.MapHtml("/", markup).MapHtml("/next", "<p>next"));
        await fixture.Page.NavigateAsync(fixture.Url("/"));
        return fixture;
    }

    private static async Task<string?> HeardAsync(LoopbackPage fixture)
        => await fixture.Page.EvaluateAsync<string>("(sessionStorage.getItem('heard') ?? '').trim()");
}
