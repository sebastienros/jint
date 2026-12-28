using System.Runtime.CompilerServices;
using Jint.Browser.Accessibility;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;
using Jint.HtmlParser;

namespace Jint.Tests.Browser.Dom;

/// <summary>
/// The list that a form gives for a name that several of its controls share:
/// https://html.spec.whatwg.org/multipage/forms.html#dom-form-nameditem and
/// https://html.spec.whatwg.org/multipage/common-dom-interfaces.html#dom-htmlformcontrolscollection-nameditem. The form
/// keeps one list for a name, as Chromium and Firefox do.
/// </summary>
[NonParallelizable]
public sealed class RadioNodeListIdentityTests
{
    private static DomTestFixture Create(string html)
    {
        var dom = DomTestFixture.Create(html);
        dom.Execute("""
            var form = document.querySelector('form'), a = document.getElementById('a'), b = document.getElementById('b');
            var same = (...lists) => lists.every(list => list instanceof RadioNodeList && list === lists[0]);
            """);
        return dom;
    }

    [Test]
    public void EveryReadOfASharedNameGivesTheSameList()
    {
        using var dom = Create("<form><input id=a name=d><input id=b name=d></form>");

        dom.Bool("""
            same(form.d, form.d, form.elements.d, form.elements.d, form.elements.namedItem('d'), form.elements.namedItem('d'),
                Object.getOwnPropertyDescriptor(form, 'd').value, Object.getOwnPropertyDescriptor(form.elements, 'd').value)
            """).Should().BeTrue();

        // It is live and it stays the one, whatever else the name gets.
        dom.Execute("var list = form.d; list.mark = 1; form.append(document.createElement('select')); form.lastChild.name = 'd';");
        dom.Text("[same(list, form.d, form.elements.d), form.d.mark, list.length].join()").Should().Be("true,1,3");
    }

    [Test]
    public void TwoNamesAndTwoFormsHaveListsOfTheirOwn()
    {
        using var dom = Create("<form><input id=c name=d><input id=c name=d></form><form><input name=d><input name=d></form>");

        dom.Bool("form.d !== form.c && form.d !== document.forms[1].d && same(form.c, form.elements.c)").Should().BeTrue();
    }

    /// <summary>
    /// The getter of the form falls back to its images, which are not in <c>elements</c>. Their list is another object, and it
    /// does not turn into the list of the controls.
    /// </summary>
    [Test]
    public void TheListOfTheImagesIsAnotherOne()
    {
        using var dom = Create("<form><img name=d><img name=d><input id=a><input id=b></form>");

        dom.Execute("var images = form.d;");
        dom.Text("[same(images, form.d), images.length, typeof form.elements.d].join()").Should().Be("true,2,undefined");

        dom.Execute("a.name = b.name = 'd'; var controls = form.d;");
        dom.Text("[same(controls, form.d, form.elements.d), controls === images, controls[0].id, images.length, images[0].localName].join()")
            .Should().Be("true,false,a,2,img");

        dom.Execute("a.name = b.name = '';");
        dom.Text("[same(images, form.d), controls.length].join()").Should().Be("true,0");
    }

    /// <summary>
    /// A list that script holds follows the name after it stopped being shared. The form lets go of it when a read finds
    /// that, so when the name is shared again there is a new list. Both show the same elements then.
    /// </summary>
    [TestCase("form.d === b", true)]
    [TestCase("form.elements.d === b", true)]
    [TestCase("form.elements.namedItem('d') === b", true)]
    [TestCase("'nothing reads the name'", false)]
    public void AListOutlivesASharedName(string readWhileNotShared, bool startsAnew)
    {
        using var dom = Create("<form><input id=a name=d><input id=b name=d></form>");

        dom.Execute("var held = form.d; a.name = 'other';");
        dom.Text("[held.length, held[0].id].join()").Should().Be("1,b");
        dom.Execute($"if (!({readWhileNotShared})) throw new Error('not the control');");
        dom.Execute("a.name = 'd'; var now = form.d;");

        dom.Bool("now !== held").Should().Be(startsAnew);
        dom.Text("[same(now, form.d, form.elements.d), now.length, held.length, held[0] === now[0]].join()").Should().Be("true,2,2,true");
    }

    [Test]
    public void ANameWithoutAnyControlEndsTheListToo()
    {
        using var dom = Create("<form><input id=a name=d><input id=b name=d></form>");

        dom.Execute("var held = form.d; a.name = b.name = ''; var none = form.d; a.name = b.name = 'd';");

        dom.Text("[none, form.d === held, same(form.d, form.elements.d), held.length].join()").Should().Be(",false,true,2");
    }

    [Test]
    public void AFormDoesNotCollectTheListsOfNamesThatAreGone()
    {
        using var dom = Create("<form id=f><input id=a><input id=b></form>");
        var controls = DomFormControlsCollection.Of(DomRealm.Of(dom.Engine), ContentDom.ElementById(dom.Document, "f")!);

        dom.Execute("for (let i = 0; i < 200; i++) { a.name = b.name = 'n' + i; if (form['n' + i].length !== 2) throw new Error('n' + i); }");

        controls.SharedListCount.Should().BeLessThanOrEqualTo(8);
    }

    [Test]
    public void AFormKeepsTheListOfEveryNameThatIsStillShared()
    {
        using var dom = Create("<form></form>");

        dom.Execute("""
            for (let i = 0; i < 100; i++) form.insertAdjacentHTML('beforeend', `<input name=n${i}><input id=n${i}>`);
            var names = Array.from({ length: 100 }, (_, i) => 'n' + i), lists = names.map(name => form[name]);
            """);

        dom.Bool("names.every((name, i) => same(lists[i], form[name], form.elements[name]) && lists[i].length === 2)").Should().BeTrue();
    }

    /// <summary>The form owns the table, and neither the table nor a list in it keeps the form.</summary>
    /// <remarks>
    /// The script assigns no property of the form. The engine's <c>ReferencePool</c> keeps the object of an assignment such as
    /// <c>innerHTML</c> until later assignments reuse the entry, whether or not a list was read.
    /// </remarks>
    [Test]
    public async Task ADroppedFormIsCollectedWithItsLists()
    {
        await using var browser = new global::Jint.Browser.Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<p></p>");
        var form = await page.RunOnLoopAsync(engine => CreateReadAndDrop(engine));
        (await page.EvaluateAsync<int>("0")).Should().Be(0);

        for (var i = 0; i < 3; i++)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }

        form.TryGetTarget(out _).Should().BeFalse("the list of a shared name must not root the form");

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference<Element> CreateReadAndDrop(Engine engine)
        {
            var form = PageRuntime.Find(engine)!.Document!.CreateElement("form");
            engine.SetValue("tmp", DomRealm.Of(engine).WrapNode(form));
            engine.Execute("""
                tmp.insertAdjacentHTML('beforeend', '<input name=d><input name=d>');
                if (tmp.d !== tmp.elements.d || tmp.d.length !== 2) throw new Error('no list');
                tmp = undefined;
                """);

            if (DomFormControlsCollection.Of(DomRealm.Of(engine), form).SharedListCount != 1)
            {
                throw new InvalidOperationException("The form keeps no list, so the test would prove nothing.");
            }

            return new WeakReference<Element>(form);
        }
    }
}
