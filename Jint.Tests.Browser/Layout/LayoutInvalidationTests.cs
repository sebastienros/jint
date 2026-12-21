using Jint.Browser;
using Jint.Browser.Dom;
using Jint.Browser.Layout;
using Jint.Browser.Runtime;
using Jint.WebApi;

namespace Jint.Tests.Browser.Layout;

public sealed class LayoutInvalidationTests
{
    private const string Markup = """
        <style>
          .unmatched { display: none }
          .gone, #target[hidden], #target[data-hide], #target[aria-hidden=true],
          body[data-hide] #target, input:checked ~ #target, input:indeterminate ~ #target,
          input:invalid ~ #target, #target:empty { display: none }
        </style>
        <input id="flag" type="checkbox"><button id="target" class="target">Save</button>
        <div id="hiddenParent" hidden></div>
        """;

    [Test]
    public async Task ConsoleDecorationPreservesLoggingAndLayoutReuseAcrossNavigation()
    {
        var options = new BrowserOptions { ConsoleSinkDecorator = sink => new PrefixConsoleSink(sink) };
        await using var browser = new global::Jint.Browser.Browser(options);
        var page = await browser.NewPageAsync();
        for (var navigation = 0; navigation < 2; navigation++)
        {
            await page.SetContentAsync(Markup);
            await InstallDiagnostics(page);
            (await page.EvaluateAsync<string>("""
                (() => {
                    const before = queryStamp();
                    const layout = layoutStamp();
                    console.error('failure');
                    const unchanged = before === queryStamp() && layout === layoutStamp();
                    document.getElementById('target').hidden = true;
                    return [
                        unchanged,
                        before !== queryStamp(),
                        layout !== layoutStamp(),
                        document.getElementById('target').getBoundingClientRect().height === 0
                    ].join(',');
                })()
                """)).Should().Be("true,true,true,true");
        }
        page.ConsoleMessages.Should().Equal("error: failure", "error: failure");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task ConsoleDecorationCannotReturnANullSink()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions
        {
            ConsoleSinkDecorator = _ => null!,
        });
        Func<Task> open = async () => await browser.NewPageAsync();
        await open.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("The console sink decorator must return a non-null sink.");
    }

    private sealed class PrefixConsoleSink : ConsoleSink
    {
        private readonly ConsoleSink _inner;

        public PrefixConsoleSink(ConsoleSink inner)
        {
            _inner = inner;
        }

        public override void Write(ConsoleLogLevel level, string message)
            => _inner.Write(level, $"{level.ToString().ToLowerInvariant()}: {message}");
    }

    [Test]
    public async Task VisibilityAndScrollReadsDoNotDiscardUnchangedMeasurements()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallDiagnostics(page);
        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              const first = queryStamp(), layout = layoutStamp();
              for (let i=0; i<10; i++) {
                if (!target.checkVisibility({visibilityProperty:true})) throw Error('not visible');
                target.scrollIntoView({block:'nearest'});
                target.offsetTop; target.offsetLeft;
              }
              return [first === queryStamp(), layout === layoutStamp()].join(',');
            })()
            """)).Should().Be("true,true");
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task VisibilityAndScrollOptionGettersStillObserveReentrantMutations(bool customized)
    {
        var options = new BrowserOptions();
        if (customized) options.ConfigureEngine(_ => { });
        await using var browser = new global::Jint.Browser.Browser(options);
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target'), out=[];
              out.push(target.checkVisibility({visibilityProperty:true}));
              out.push(target.checkVisibility({get visibilityProperty(){
                target.style.visibility='hidden'; return true;
              }}));
              target.style.visibility='visible';
              target.getBoundingClientRect();
              target.scrollIntoView({get block(){
                target.style.display='none'; return 'nearest';
              }});
              out.push(target.getBoundingClientRect().height);
              target.style.display='block';
              out.push(target.checkVisibility({visibilityProperty:true}));
              return out.join(',');
            })()
            """)).Should().Be("true,false,0,true");
    }

    [Test]
    public async Task TextAndAttributesCanChangeGeometryOutsideTheMutatedSubtree()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <style>
            body:has(#editor:empty) #later, #editor[data-hide] ~ #later {display:none}
            </style>
            <div id="editor">text</div><button id="later">Save</button>
            """);
        (await page.EvaluateAsync<string>("""
            (() => {
              const later=document.getElementById('later'), editor=document.getElementById('editor');
              const heights=[later.offsetHeight,document.body.offsetHeight];
              editor.textContent='';
              heights.push(later.offsetHeight,document.body.offsetHeight);
              editor.textContent='text';
              heights.push(later.offsetHeight,document.body.offsetHeight);
              editor.setAttribute('data-hide','');
              heights.push(later.offsetHeight,document.body.offsetHeight);
              return heights.join(',');
            })()
            """)).Should().Be("16,48,0,32,16,48,0,32");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task UnchangedReadsShareMeasurementsAndCompleteLayouts()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallDiagnostics(page);

        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              const before = target.getBoundingClientRect();
              const first = queryStamp();
              for (let i = 0; i < 10; i++) {
                target.getClientRects(); target.clientWidth; target.offsetHeight;
                document.querySelector('#target').getBoundingClientRect();
                getComputedStyle(target).width;
              }
              const second = queryStamp();
              document.elementFromPoint(1, before.top + 1);
              const full = layoutStamp();
              document.elementFromPoint(1, before.top + 1);
              return [first, second, queryStamp(), full, layoutStamp()].join(',');
            })()
            """)).Should().Be("1,1,1,1,1");
    }

    [TestCase("target.hidden = true")]
    [TestCase("target.classList.add('gone')")]
    [TestCase("target.classList.toggle('gone')")]
    [TestCase("target.className = 'gone'")]
    [TestCase("target.setAttribute('hidden', '')")]
    [TestCase("target.setAttributeNS(null, 'hidden', '')")]
    [TestCase("target.attributes.getNamedItem('class').value = 'gone'")]
    [TestCase("const a = document.createAttribute('hidden'); target.attributes.setNamedItem(a)")]
    [TestCase("target.dataset.hide = 'yes'")]
    [TestCase("target.ariaHidden = 'true'")]
    [TestCase("target.style.display = 'none'")]
    [TestCase("target.style.setProperty('display', 'none', 'important')")]
    [TestCase("target.style.cssText = 'display: none'")]
    [TestCase("document.styleSheets[0].cssRules[0].selectorText = '.target'")]
    [TestCase("document.styleSheets[0].insertRule('.target { display: none }', 0)")]
    [TestCase("document.styleSheets[0].cssRules[1].style.setProperty('display', 'none'); target.className = 'gone'")]
    [TestCase("document.querySelector('style').textContent = '.target { display: none }'")]
    [TestCase("target.firstChild.replaceData(0, 99999, '')")]
    [TestCase("document.getElementById('flag').checked = true")]
    [TestCase("document.getElementById('flag').indeterminate = true")]
    [TestCase("document.getElementById('flag').setCustomValidity('invalid')")]
    [TestCase("document.getElementById('hiddenParent').appendChild(target)")]
    [TestCase("target.remove()")]
    [TestCase("document.body.removeChild(target)")]
    [TestCase("target.replaceWith(document.createElement('span'))")]
    [TestCase("target.outerHTML = '<span>replacement</span>'")]
    [TestCase("target.innerHTML = ''")]
    [TestCase("target.textContent = ''")]
    [TestCase("target.firstChild.data = ''")]
    [TestCase("target.replaceChildren()")]
    [TestCase("const range = document.createRange(); range.selectNodeContents(target); range.deleteContents()")]
    [TestCase("const range = document.createRange(); range.selectNodeContents(target); const s = getSelection(); s.addRange(range); s.deleteFromDocument()")]
    public async Task EveryMutationRefreshesWarmGeometryWithinTheSameScript(string mutation)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallDiagnostics(page);

        (await page.EvaluateAsync<string>($$"""
            (() => {
              const target = document.getElementById('target');
              const before = target.getBoundingClientRect().height;
              const first = queryStamp();
              {{mutation}};
              const after = target.getBoundingClientRect().height;
              return [before, after, queryStamp() > first, queryStamp() === queryStamp()].join(',');
            })()
            """)).Should().Be("16,0,true,true");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task NamedDeletionAndCssomChangesRefreshTheCache()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <style>#target:not([data-show]) {display:none}</style>
            <button id="target" data-show="">Save</button>
            """);
        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              const height = () => target.getBoundingClientRect().height;
              const result = [height()];
              delete target.dataset.show; result.push(height());
              const sheet = document.styleSheets[0];
              sheet.disabled = true; result.push(height());
              sheet.disabled = false; result.push(height());
              sheet.media.mediaText = 'not all'; result.push(height());
              sheet.media.mediaText = 'all'; result.push(height());
              sheet.cssRules[0].style.removeProperty('display'); result.push(height());
              sheet.cssRules[0].style.cssText = 'display:none'; result.push(height());
              sheet.deleteRule(0); result.push(height());
              return result.join(',');
            })()
            """)).Should().Be("16,0,16,0,16,0,16,0,16");
    }

    [Test]
    public async Task ArgumentReentryAndFailedWritesDoNotLeaveAReusableIntermediateResult()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallDiagnostics(page);
        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              const heights = [target.getBoundingClientRect().height];
              target.setAttribute('class', {toString() {
                heights.push(target.getBoundingClientRect().height);
                target.hidden = true;
                heights.push(target.getBoundingClientRect().height);
                target.hidden = false;
                heights.push(target.getBoundingClientRect().height);
                return 'gone';
              }});
              heights.push(target.getBoundingClientRect().height);
              try { target.appendChild(target); } catch (_) {}
              heights.push(target.getBoundingClientRect().height);
              return heights.join(',') + '|' + (queryStamp() === queryStamp());
            })()
            """)).Should().Be("16,16,0,16,0,0|true");
    }

    [Test]
    public async Task NativeActivationAndRollbackAreVisibleInsideAndAfterListeners()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              const flag = document.getElementById('flag');
              const heights = [target.getBoundingClientRect().height];
              flag.addEventListener('click', e => {
                heights.push(target.getBoundingClientRect().height);
                e.preventDefault();
              });
              flag.dispatchEvent(new MouseEvent('click', {bubbles:true, cancelable:true}));
              heights.push(target.getBoundingClientRect().height);
              return heights.join(',');
            })()
            """)).Should().Be("16,0,16");
    }

    // Page.SelectAsync reaches the option's activation behaviour from a host request rather than from a click,
    // so the mutation scope has to be the algorithm's own rather than the click's. Selectedness is native select
    // state, not an attribute, so a DOM mutation counter would not see this write either (#4138).
    [Test]
    public async Task HostSelectionIsVisibleToThePagesOwnChangeListener()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <select id="pick" multiple><option value="a">a</option><option value="b" selected>b</option><option value="c">c</option></select>
            """);
        await page.EvaluateAsync("""
            const pick = document.getElementById('pick');
            var seen = [];
            pick.addEventListener('change', () =>
              seen.push(pick.selectedOptions.length + '/' + pick.querySelectorAll('option:checked').length));
            var before = pick.selectedOptions.length;
            """);

        (await page.SelectAsync("#pick", "c")).Should().BeTrue();
        (await page.WaitForIdleAsync(Jint.Tests.TestBudgets.WedgeCeiling)).Should().BeTrue();

        (await page.EvaluateAsync<string>("before + '|' + seen.join()")).Should().Be("1|2/2");
    }

    [Test]
    public async Task HostSelectionRefreshesWarmGeometryOfAFocusedSelect()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <style>option:checked { display: none }</style>
            <select id="pick" multiple><option value="a">a</option><option value="b" selected>b</option><option value="c">c</option></select>
            <a id="after" href="#x">after</a>
            """);
        // Focused first, so the host request's own focus step changes nothing the cache checks.
        (await page.EvaluateAsync<string>("""
            const pick = document.getElementById('pick');
            const after = document.getElementById('after');
            pick.focus();
            var read = () => [pick.selectedOptions.length, after.getBoundingClientRect().top,
              document.body.getBoundingClientRect().height].join(',');
            read(); read()
            """)).Should().Be("1,80,80");

        (await page.SelectAsync("#pick", "c")).Should().BeTrue();

        (await page.EvaluateAsync<string>("read()")).Should().Be("2,64,64");
    }

    [Test]
    public async Task ParserCallbacksDoNotRetainConstructionResults()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("""
            <script>var heights = [document.body ? document.body.getBoundingClientRect().height : 0];</script>
            <div>one</div>
            <script>heights.push(document.body.getBoundingClientRect().height);</script>
            <div>two</div>
            <script>heights.push(document.body.getBoundingClientRect().height);</script>
            """);
        (await page.EvaluateAsync<string>("heights.join(',') + ',' + document.body.getBoundingClientRect().height"))
            .Should().Be("0,32,48,48");
    }

    [Test]
    public async Task HostConfigurationAndUnknownNativeCallbacksKeepQueriesFresh()
    {
        await using var browser = new global::Jint.Browser.Browser(new BrowserOptions().ConfigureEngine(_ => { }));
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallDiagnostics(page);
        (await page.EvaluateAsync<bool>("queryStamp() !== queryStamp()")).Should().BeTrue();

        (await page.RunOnLoopAsync(engine =>
        {
            var runtime = PageRuntime.Find(engine)!;
            var target = DomDocumentReads.ById(runtime.Dom, runtime.Document!, "target")!;
            var before = runtime.Layout.ClientBoxOf(target)!.Value.Height;
            target.SetAttribute("hidden", "");
            return before > 0 && runtime.Layout.ClientBoxOf(target) is null;
        })).Should().BeTrue();
    }

    [Test]
    public async Task SeparatePagesAndNavigationOwnTheirCacheLifetimes()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var first = await browser.NewPageAsync();
        var second = await browser.NewPageAsync();
        foreach (var page in new[] { first, second })
        {
            await page.SetContentAsync(Markup);
            await InstallDiagnostics(page);
            (await page.EvaluateAsync<int>("queryStamp()")).Should().Be(1);
        }
        await first.EvaluateAsync("document.getElementById('target').hidden = true");
        (await second.EvaluateAsync<int>("queryStamp()")).Should().Be(1);
        (await first.EvaluateAsync<int>("queryStamp()")).Should().Be(2);
        await first.SetContentAsync("<div>replacement</div>");
        (await first.EvaluateAsync<double>("document.body.getBoundingClientRect().height")).Should().Be(32);
        (await second.EvaluateAsync<double>("document.getElementById('target').getBoundingClientRect().height"))
            .Should().Be(16);
    }

    [Test]
    public async Task CustomElementReactionsCannotRetainIntermediateGeometry()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<x-box id='target'>Save</x-box>");
        await InstallDiagnostics(page);
        (await page.EvaluateAsync<string>("""
            (() => {
              let during, height;
              customElements.define('x-box', class extends HTMLElement {
                static get observedAttributes() { return ['data-x']; }
                attributeChangedCallback() {
                  during = queryStamp() === queryStamp();
                  this.hidden = true;
                  height = this.getBoundingClientRect().height;
                }
              });
              const target = document.getElementById('target');
              const before = target.getBoundingClientRect().height;
              target.setAttribute('data-x', 'value');
              return [before, during, height, target.getBoundingClientRect().height,
                queryStamp() === queryStamp()].join(',');
            })()
            """)).Should().Be("16,false,0,0,true");
    }

    [TestCase("<style>@import url('data:text/css,button%7Bdisplay:block%7D');</style>")]
    [TestCase("<link rel='stylesheet' href='data:text/css,button%7Bdisplay:block%7D'>")]
    public async Task NativeResourceAttachmentReusesUntilTheAttachedSheetChanges(string styles)
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(styles + "<button id='target'>Save</button>");
        await InstallDiagnostics(page);
        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              const root = document.styleSheets[0];
              const sheet = root.cssRules[0].styleSheet || root;
              const before = target.getBoundingClientRect().height;
              const first = queryStamp();
              const reused = first === queryStamp();
              sheet.cssRules[0].style.display = 'none';
              const hidden = target.getBoundingClientRect().height;
              const changed = queryStamp() > first;
              const hiddenStamp = queryStamp();
              const hiddenReused = hiddenStamp === queryStamp();
              sheet.cssRules[0].style.display = 'block';
              const restored = target.getBoundingClientRect().height;
              return [before, reused, hidden, changed, hiddenReused, restored,
                queryStamp() > hiddenStamp, queryStamp() === queryStamp()].join(',');
            })()
            """)).Should().Be("16,true,0,true,true,16,true,true");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task CoverageStartedAfterWarmReadsObservesTheDocumentAndThenAllowsReuseAgain()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<style>button{display:block}</style><button id='target'>Save</button>");
        await InstallDiagnostics(page);
        var tracker = new global::Jint.Browser.Dom.Views.CssRuleUsageTracker();
        await page.RunOnLoopAsync(engine =>
        {
            tracker.Rebind(PageRuntime.Find(engine)!.Document);
            return 0;
        });
        (await page.EvaluateAsync<bool>("queryStamp() === queryStamp()")).Should().BeTrue();
        global::Jint.Browser.Dom.Views.CssRuleUsage.Arm(tracker);
        try
        {
            (await page.EvaluateAsync<bool>("queryStamp() !== queryStamp()")).Should().BeTrue();
            await page.EvaluateAsync("document.getElementById('target').getBoundingClientRect()");
            (await page.RunOnLoopAsync(_ => tracker.TakeDelta().Length)).Should().Be(1);
        }
        finally
        {
            global::Jint.Browser.Dom.Views.CssRuleUsage.Disarm(tracker);
        }
        (await page.EvaluateAsync<bool>("queryStamp() === queryStamp()")).Should().BeTrue();
    }

    [Test]
    public async Task InsertingAnImportInvalidatesBeforeAndAfterItsSheetArrives()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync(Markup);
        await InstallDiagnostics(page);
        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              const before = target.getBoundingClientRect().height;
              const first = queryStamp();
              document.styleSheets[0].insertRule("@import url('data:text/css,button%7Bdisplay:none%7D');", 0);
              const changed = queryStamp() > first;
              const pending = document.styleSheets[0].cssRules[0].styleSheet === null;
              window.pendingImportStamp = queryStamp();
              return [before, changed, pending, queryStamp() === queryStamp()].join(',');
            })()
            """)).Should().Be("16,true,true,true");
        (await page.WaitForAsync("document.styleSheets[0].cssRules[0].styleSheet !== null", TestBudgets.WedgeCeiling))
            .Should().BeTrue();
        (await page.EvaluateAsync<string>("""
            (() => {
              const target = document.getElementById('target');
              const hidden = target.getBoundingClientRect().height;
              const changed = queryStamp() > window.pendingImportStamp;
              const first = queryStamp();
              const reused = first === queryStamp();
              document.styleSheets[0].deleteRule(0);
              return [hidden, changed, reused, target.getBoundingClientRect().height,
                queryStamp() > first, queryStamp() === queryStamp()].join(',');
            })()
            """)).Should().Be("0,true,true,16,true,true");
        page.Errors.Should().BeEmpty();
    }

    [Test]
    public async Task NarrowedControlStateInvalidationUpdatesLayoutWhenRulesObserveControlStateAndReusesOtherwise()
    {
        await using var browser = new global::Jint.Browser.Browser();

        // When no style rule observes control state, filling an input must retain cached layout
        // measurements (no "control-state" measurement discard) while keeping geometry accurate.
        var plain = await browser.NewPageAsync();
        await plain.SetContentAsync("<input id='name' type='text'><div id='box'>content</div>");
        var plainDiagnostics = await plain.RunOnLoopAsync(engine =>
        {
            var d = new PageLayoutDiagnostics();
            PageRuntime.Find(engine)!.Layout.Diagnostics = d;
            return d;
        });
        (await plain.EvaluateAsync<double>("document.getElementById('box').getBoundingClientRect().height")).Should().Be(16);
        (await plain.FillAsync("#name", "Alice")).Should().BeTrue();
        (await plain.EvaluateAsync<string>("document.getElementById('box').getBoundingClientRect().height + ',' + document.getElementById('name').value"))
            .Should().Be("16,Alice");
        var (plainRetained, plainReasons) = await plain.RunOnLoopAsync(_ =>
            (plainDiagnostics.RetainedQueries, plainDiagnostics.MeasurementDiscardReasons.Keys.ToArray()));
        plainRetained.Should().BeGreaterThan(0);
        plainReasons.Should().NotContain("control-state");

        // When a style rule observes :checked, clicking the checkbox MUST discard measurements and update layout immediately.
        var reactive = await browser.NewPageAsync();
        await reactive.SetContentAsync("""
            <style>
              #panel { display: none; }
              #toggle:checked ~ #panel { display: block; }
            </style>
            <input id="toggle" type="checkbox">
            <div id="panel">visible when checked</div>
            """);
        var reactiveDiagnostics = await reactive.RunOnLoopAsync(engine =>
        {
            var d = new PageLayoutDiagnostics();
            PageRuntime.Find(engine)!.Layout.Diagnostics = d;
            return d;
        });
        (await reactive.EvaluateAsync<double>("document.getElementById('panel').getBoundingClientRect().height")).Should().Be(0);
        (await reactive.ClickAsync("#toggle")).Should().BeTrue();
        (await reactive.EvaluateAsync<double>("document.getElementById('panel').getBoundingClientRect().height")).Should().Be(16);
        (await reactive.ClickAsync("#toggle")).Should().BeTrue();
        (await reactive.EvaluateAsync<double>("document.getElementById('panel').getBoundingClientRect().height")).Should().Be(0);
        var reactiveReasons = await reactive.RunOnLoopAsync(_ => reactiveDiagnostics.MeasurementDiscardReasons.Keys.ToArray());
        reactiveReasons.Should().NotBeEmpty();
    }

    // Read-only diagnostic callbacks installed by the test on the page loop. No Browser option or native
    // mutator is exposed: the public evaluation still exercises exactly the default cache eligibility.
    private static Task<int> InstallDiagnostics(Page page) => page.RunOnLoopAsync(engine =>
    {
        var layout = PageRuntime.Find(engine)!.Layout;
        FlatLayout.SizeQuery? previous = null;
        FlatLayout? full = null;
        var queries = 0;
        var layouts = 0;
        engine.SetValue("queryStamp", () =>
        {
            var current = layout.MeasureSizes();
            if (!ReferenceEquals(previous, current))
            {
                previous = current;
                queries++;
            }
            return queries;
        });
        engine.SetValue("layoutStamp", () =>
        {
            var current = layout.Current();
            if (!ReferenceEquals(full, current))
            {
                full = current;
                layouts++;
            }
            return layouts;
        });
        return 0;
    });
}
