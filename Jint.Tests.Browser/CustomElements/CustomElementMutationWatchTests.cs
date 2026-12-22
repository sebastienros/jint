#nullable enable

using Jint.Browser;
using Jint.Browser.CustomElements;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;
using Jint.HtmlParser;
using Jint.Tests.Browser.Navigation;

namespace Jint.Tests.Browser.CustomElements;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// What a script-driven DOM mutation pays for custom elements while nothing is defined, and what a later
/// <c>define</c> must still find.
/// </summary>
/// <remarks>
/// <para>
/// <b>The cost half.</b> Every generated mutator calls <c>DomFailures.PrepareMutation</c>, which let the
/// custom element registry watch the receiver's document (and shadow root) with a native
/// <c>ChildList + Subtree</c> subscription. With no definition every reaction that subscription feeds is a
/// no-op — a connected, disconnected or attribute reaction needs an element in the custom state, and an
/// upgrade needs a definition — so the subscription only manufactured a <c>MutationRecord</c> per mutation
/// and a microtask to throw it away. The registry therefore installs nothing until <c>define</c>.
/// </para>
/// <para>
/// <b>The semantics half</b> pins what that gating could have lost, each time with script mutation
/// traffic <i>before</i> the definition so a missed record would show: https://html.spec.whatwg.org/multipage/custom-elements.html#dom-customelementregistry-define
/// step 14 upgrades the shadow-including descendants of the document at <c>define</c> time, and
/// https://dom.spec.whatwg.org/#concept-node-insert (connectedCallback) and
/// https://dom.spec.whatwg.org/#concept-node-remove (disconnectedCallback) cover every later change.
/// </para>
/// </remarks>
public sealed class CustomElementMutationWatchTests
{
    private const string HostPage = "<!doctype html><head></head><body><div id=\"host\"></div></body>";

    // Script-driven appendChild / insertBefore / removeChild, the three mutators the page hot path is made of,
    // all through the generated bindings.
    private const string Churn = """
        var churnHost = document.getElementById('host');
        function churn(n) {
          for (let i = 0; i < n; i++) {
            const a = document.createElement('div'), b = document.createElement('span');
            churnHost.appendChild(a);
            churnHost.insertBefore(b, a);
            churnHost.removeChild(a);
            churnHost.removeChild(b);
          }
        }
        """;

    private static async Task<Page> PageWith(Browser browser, string html = HostPage)
    {
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(html);
        return page;
    }

    private static int RegistrationsOn(Node node) => node.MutationRegistrations?.Count ?? 0;

    [Test]
    public async Task AnUndefinedRegistryInstallsNoSubscriptionOnTheDocumentOrAShadowRoot()
    {
        await using var browser = new Browser();
        var page = await PageWith(browser);

        var observed = await page.RunOnLoopAsync(engine =>
        {
            var document = PageRuntime.Find(engine)!.Document!;
            engine.Execute(Churn + """
                var root = churnHost.attachShadow({mode: 'open'});
                root.appendChild(document.createElement('b'));
                churn(5);
                """);
            var shadow = (ShadowRoot) ((IDomWrapper) engine.Evaluate("root").AsObject()).DomTarget;

            // Baseline: no registry exists at all, so these are the page's own subscriptions (the resource
            // watch), shadow root included because the parser driver watches one on its first mutation.
            CustomElementRegistry.Of(engine).Should().BeNull("a page that never mentions customElements builds no registry");
            var documentBaseline = RegistrationsOn(document);
            var shadowBaseline = RegistrationsOn(shadow);

            // The registry now exists, with nothing defined.
            engine.Execute("void customElements.get('x-warm'); root.appendChild(document.createElement('p')); churn(5);");
            var registry = CustomElementRegistry.Of(engine);
            registry.Should().NotBeNull();
            registry!.HasDefinitions.Should().BeFalse();

            return (documentBaseline, shadowBaseline, document: RegistrationsOn(document), shadow: RegistrationsOn(shadow));
        });

        observed.document.Should().Be(observed.documentBaseline,
            "an empty registry must not add a document-wide ChildList subscription: it would queue a MutationRecord per mutation");
        observed.shadow.Should().Be(observed.shadowBaseline, "and no subscription on a shadow root either");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task TheFirstDefineInstallsTheWatchThatLaterMutationsRely()
    {
        await using var browser = new Browser();
        var page = await PageWith(browser);

        var observed = await page.RunOnLoopAsync(engine =>
        {
            var document = PageRuntime.Find(engine)!.Document!;
            engine.Execute(Churn + "void customElements.get('x-warm'); churn(3);");
            var before = RegistrationsOn(document);
            engine.Execute("customElements.define('x-late', class extends HTMLElement {}); churn(3);");
            return (before, after: RegistrationsOn(document));
        });

        observed.after.Should().BeGreaterThan(observed.before,
            "once a definition exists the registry must watch the document to deliver connected and disconnected reactions");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AMutationLoopWithAnUndefinedRegistryAllocatesNoMoreThanOneWithoutARegistry()
    {
        await using var browser = new Browser();
        var plain = await PageWith(browser);
        var warmed = await PageWith(browser);
        await warmed.EvaluateAsync("void customElements.get('x-warm');");

        // Both pages run the identical loop; the only difference is that one has a registry with no definitions.
        // Allocation on the page-loop thread is counted exactly, so what is asserted is a difference rather
        // than a number, and each page is measured alternately so tiering cannot favour one of them.
        const int iterations = 300;
        async Task Prepare(Page page)
        {
            await page.RunOnLoopAsync(engine =>
            {
                engine.Execute(Churn);
                for (var i = 0; i < 6; i++) engine.Execute("churn(" + iterations + ")");
                return true;
            });
        }

        static Task<long> Measure(Page page) => page.RunOnLoopAsync(engine =>
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            engine.Execute("churn(" + iterations + ")");
            return GC.GetAllocatedBytesForCurrentThread() - before;
        });

        await Prepare(plain);
        await Prepare(warmed);

        long plainBytes = long.MaxValue, warmedBytes = long.MaxValue;
        for (var round = 0; round < 4; round++)
        {
            plainBytes = Math.Min(plainBytes, await Measure(plain));
            warmedBytes = Math.Min(warmedBytes, await Measure(warmed));
        }

        var extraPerIteration = (warmedBytes - plainBytes) / (double) iterations;
        extraPerIteration.Should().BeLessThan(48,
            "an empty registry costs no allocation per mutation (plain {0} B, with registry {1} B over {2} iterations of four mutations)",
            plainBytes, warmedBytes, iterations);
        plain.Errors.Should().BeEmpty();
        warmed.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ElementsInsertedBeforeDefineAreUpgradedAtDefineInTreeOrderAfterScriptMutationTraffic()
    {
        await using var browser = new Browser();
        var page = await PageWith(browser);

        (await page.EvaluateAsync<string>(Churn + """
            void customElements.get('x-warm');
            window.log = [];
            churn(10);
            const pre = document.createElement('x-pre'); pre.id = 'pre';
            document.body.appendChild(pre);
            document.body.insertBefore(document.createElement('p'), pre);
            const nested = document.createElement('div');
            nested.innerHTML = '<x-pre id="deep"></x-pre>';
            document.body.appendChild(nested);
            churn(10);
            class Pre extends HTMLElement {
              constructor() { super(); log.push('ctor:' + this.id); }
              connectedCallback() { log.push('connected:' + this.id); }
            }
            customElements.define('x-pre', Pre);
            log.push('defined');
            log.push('brands:' + (pre instanceof Pre) + ':' + (nested.firstChild instanceof Pre));
            log.join('|');
            """)).Should().Be("ctor:pre|connected:pre|ctor:deep|connected:deep|defined|brands:true:true");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ConnectedAndDisconnectedFollowADefinitionThatCameAfterUndefinedTraffic()
    {
        await using var browser = new Browser();
        var page = await PageWith(browser);

        (await page.EvaluateAsync<string>(Churn + """
            void customElements.get('x-warm');
            window.log = [];
            churn(10);
            class Thing extends HTMLElement {
              connectedCallback() { log.push('connected:' + this.id); }
              disconnectedCallback() { log.push('disconnected:' + this.id); }
            }
            customElements.define('x-thing', Thing);
            const el = document.createElement('x-thing'); el.id = 'one';
            document.body.appendChild(el);
            log.push('after-append');
            el.remove();
            log.push('after-remove');
            document.body.appendChild(el);
            churnHost.appendChild(el);
            log.push('after-move');
            churnHost.removeChild(el);
            log.join('|');
            """)).Should().Be(
                "connected:one|after-append|disconnected:one|after-remove|connected:one|disconnected:one|connected:one|after-move|disconnected:one");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ACustomElementInAShadowRootBuiltBeforeDefineKeepsItsReactionsWhenAnotherTreeMovesItOut()
    {
        await using var browser = new Browser();
        var page = await PageWith(browser);

        // The shadow root is mutated by script before define. After define the element is moved out by a
        // receiver in the light tree, a mutation of the shadow root that no receiver in it performs, so the
        // shadow root must already be watched by then.
        (await page.EvaluateAsync<string>("""
            void customElements.get('x-warm');
            window.log = [];
            const host = document.createElement('div'); host.id = 'shadow-host';
            document.body.appendChild(host);
            const root = host.attachShadow({mode: 'open'});
            const pre = document.createElement('x-shadow'); pre.id = 'pre';
            root.appendChild(document.createElement('p'));
            root.appendChild(pre);
            root.removeChild(root.firstChild);
            class Shadowy extends HTMLElement {
              connectedCallback() { log.push('connected:' + this.id); }
              disconnectedCallback() { log.push('disconnected:' + this.id); }
            }
            customElements.define('x-shadow', Shadowy);
            log.push('defined');
            document.body.appendChild(pre);
            log.push('moved');
            const late = document.createElement('x-shadow'); late.id = 'late';
            root.appendChild(late);
            late.remove();
            log.join('|');
            """)).Should().Be("connected:pre|defined|disconnected:pre|connected:pre|moved|connected:late|disconnected:late");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AShadowRootCreatedAfterDefineReportsItsCustomElementsConnection()
    {
        await using var browser = new Browser();
        var page = await PageWith(browser);

        (await page.EvaluateAsync<string>(Churn + """
            void customElements.get('x-warm');
            window.log = [];
            churn(5);
            class Inner extends HTMLElement {
              connectedCallback() { log.push('connected:' + this.id); }
              disconnectedCallback() { log.push('disconnected:' + this.id); }
            }
            customElements.define('x-inner', Inner);
            const host = document.createElement('div');
            const root = host.attachShadow({mode: 'open'});
            const inner = document.createElement('x-inner'); inner.id = 'inner';
            root.appendChild(inner);
            log.push('detached-built');
            document.body.appendChild(host);
            host.remove();
            root.removeChild(inner);
            root.appendChild(inner);
            log.join('|');
            """)).Should().Be("detached-built|connected:inner|disconnected:inner");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AttributeChangedCallbackReportsOldValuesAfterUndefinedTraffic()
    {
        await using var browser = new Browser();
        var page = await PageWith(browser);

        (await page.EvaluateAsync<string>(Churn + """
            void customElements.get('x-warm');
            window.log = [];
            churn(10);
            const pre = document.createElement('x-attr'); pre.id = 'pre';
            pre.setAttribute('a', '1');
            document.body.appendChild(pre);
            class Attr extends HTMLElement {
              static get observedAttributes() { return ['a']; }
              attributeChangedCallback(name, oldValue, newValue) { log.push(name + ':' + oldValue + '>' + newValue); }
              connectedCallback() { log.push('connected'); }
            }
            customElements.define('x-attr', Attr);
            pre.setAttribute('a', '2');
            pre.setAttribute('a', '3');
            pre.removeAttribute('a');
            const detached = document.createElement('x-attr');
            detached.setAttribute('a', 'x');
            detached.setAttribute('a', 'y');
            log.join('|');
            """)).Should().Be("a:null>1|connected|a:1>2|a:2>3|a:3>null|a:null>x|a:x>y");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task AdoptedConnectedAndDisconnectedStillRunAfterTrafficInAForeignDocument()
    {
        await using var browser = new Browser();
        var page = await PageWith(browser);

        (await page.EvaluateAsync<string>(Churn + """
            void customElements.get('x-warm');
            window.log = [];
            const other = document.implementation.createHTMLDocument('foreign');
            other.body.appendChild(other.createElement('div'));
            other.body.removeChild(other.body.firstChild);
            churn(5);
            class Wanderer extends HTMLElement {
              connectedCallback() { log.push('connected:' + (this.ownerDocument === other)); }
              disconnectedCallback() { log.push('disconnected:' + (this.ownerDocument === other)); }
              adoptedCallback(oldDocument, newDocument) {
                log.push('adopted:' + (oldDocument === document) + ':' + (newDocument === other) + ':' + arguments.length);
              }
            }
            customElements.define('x-wanderer', Wanderer);
            const el = document.createElement('x-wanderer');
            other.adoptNode(el);
            other.body.appendChild(el);
            other.body.removeChild(el);
            document.adoptNode(el);
            log.join('|');
            """)).Should().Be("adopted:true:true:2|connected:true|disconnected:true|adopted:false:false:2");
        page.Errors.Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task DynamicScriptsStylesheetsAndStylesStillLoadWithARegistry(bool defined)
    {
        await using var loopback = await LoopbackPage.CreateAsync(server => server
            .Map("/dynamic.js", _ => LoopbackResponse.Script("window.events.push('external');"))
            .Map("/site.css", _ => LoopbackResponse.Css("body { font-size: 33px; }"))
            .MapHtml("/", "<!doctype html><html><head></head><body><div id=\"host\"></div></body></html>"));
        await loopback.Page.NavigateAsync(loopback.Url("/"));

        // The registry exists; with `defined` it also has a definition, which switches its watch on.
        await loopback.Page.EvaluateAsync(defined
            ? "customElements.define('x-present', class extends HTMLElement {}); window.events = [];"
            : "void customElements.get('x-warm'); window.events = [];");

        await loopback.Page.EvaluateAsync("""
            var inline = document.createElement('script');
            inline.textContent = "window.events.push('inline')";
            document.body.appendChild(inline);
            events.push('after-inline');

            var external = document.createElement('script');
            external.src = '/dynamic.js';
            document.head.appendChild(external);

            var link = document.createElement('link');
            link.rel = 'stylesheet';
            link.href = '/site.css';
            link.onload = () => events.push('css');
            document.head.appendChild(link);

            var style = document.createElement('style');
            style.textContent = 'span { font-size: 21px }';
            document.head.appendChild(style);

            var host = document.getElementById('host');
            var root = host.attachShadow({mode: 'open'});
            var shadowStyle = document.createElement('style');
            shadowStyle.textContent = 'p { font-size: 11px }';
            root.appendChild(shadowStyle);
            """);
        (await loopback.Page.WaitForIdleAsync(TestBudgets.WedgeCeiling)).Should().BeTrue();

        (await loopback.Page.EvaluateAsync<string>("events.slice().sort().join('|')"))
            .Should().Be("after-inline|css|external|inline");
        (await loopback.Page.EvaluateAsync<string>("getComputedStyle(document.body).fontSize")).Should().Be("33px");
        (await loopback.Page.EvaluateAsync<int>("document.styleSheets.length")).Should().BeGreaterThanOrEqualTo(2);
        (await loopback.Page.EvaluateAsync<int>("root.styleSheets.length")).Should().Be(1);
        loopback.Page.Errors.Should().BeEmpty();
    }
}
