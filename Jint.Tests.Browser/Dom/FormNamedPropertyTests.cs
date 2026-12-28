#nullable enable

using Jint.Browser.Dom;

namespace Jint.Tests.Browser.Dom;

using Browser = global::Jint.Browser.Browser;

/// <summary>
/// The names of a form as properties: https://webidl.spec.whatwg.org/#js-legacy-platform-objects for an interface that is
/// <c>[LegacyOverrideBuiltIns, LegacyUnenumerableNamedProperties]</c> and has no setter and no deleter
/// (https://html.spec.whatwg.org/multipage/forms.html#the-form-element).
/// </summary>
public sealed class FormNamedPropertyTests
{
    private const string Page = "<form id=f><input id=i name=late></form><form id=other></form>";

    private const string Setup = """
        var form = document.getElementById('f'), i = document.getElementById('i');
        var attempt = action => { try { return String(action()); } catch (e) { return e.name; } };
        """;

    [Test]
    public void NamesDoNotEnumerateAndIndicesDo()
    {
        using var dom = Create();

        dom.Text("var seen = []; for (var key in form) if (Object.hasOwn(form, key)) seen.push(key); seen.join()").Should().Be("0");
        dom.Text("Object.keys(form).join()").Should().Be("0");
        dom.Text("Object.keys({ ...form }).join()").Should().Be("0");
        dom.Text("Object.keys(Object.assign({}, form)).join()").Should().Be("0");
        dom.Text("['0', 'i', 'late'].map(key => form.propertyIsEnumerable(key)).join()").Should().Be("true,false,false");
        dom.Text("['0', 'late'].map(key => { var d = Object.getOwnPropertyDescriptor(form, key); return [d.value === i, d.writable, d.enumerable, d.configurable].join(); }).join(' ')")
            .Should().Be("true,false,true,true true,false,false,true");

        // They are own properties all the same.
        dom.Text("Object.getOwnPropertyNames(form).join()").Should().Be("0,i,late");
        dom.Bool("'late' in form && Object.hasOwn(form, 'late')").Should().BeTrue();
    }

    [TestCase("o.late = 1; o.late", "1")]
    [TestCase("(function () { 'use strict'; o.late = 1; return o.late; })()", "1")]
    [TestCase("Reflect.set(o, 'late', 1) + ' ' + o.late", "true 1")]
    [TestCase("Reflect.set(form, 'late', 1, o) + ' ' + o.late", "true 1")]
    [TestCase("o.late += '!'; Object.hasOwn(o, 'late')", "true")]
    // The names are ignored, the indices are not: they stay read-only for whoever inherits them.
    [TestCase("Reflect.set(o, '0', 1) + ' ' + Object.hasOwn(o, '0')", "false false")]
    [TestCase("Reflect.set(o, '7', 1) + ' ' + Object.hasOwn(o, '7')", "true true")]
    public void AnAssignmentThroughAnInheritingObjectCreatesThePropertyThere(string script, string expected)
    {
        using var dom = Create();
        dom.Execute("var o = Object.create(form);");

        dom.Evaluate(script).ToString().Should().Be(expected);
        dom.Bool("form.late === i && form[0] === i").Should().BeTrue();
    }

    [Test]
    public void AnAssignmentToTheFormItselfIsRefused()
    {
        using var dom = Create();

        dom.Execute("form.late = 1; form[0] = 1; form[7] = 1;");
        dom.Bool("form.late === i && form[0] === i && form[7] === undefined").Should().BeTrue();
        dom.Text("['late', '0', '7'].map(key => attempt(() => { 'use strict'; form[key] = 1; })).join()").Should().Be("TypeError,TypeError,TypeError");
        dom.Text("['late', '0', '7'].map(key => Reflect.set(form, key, 1)).join()").Should().Be("false,false,false");
    }

    /// <summary>
    /// <c>[[Set]]</c> looks past the name to the prototypes, so a control does not take the setter of an attribute away.
    /// </summary>
    [Test]
    public void AnAssignmentReachesTheSetterThatAControlHides()
    {
        using var dom = Create();

        dom.Execute("i.name = 'target'; form.target = 'frame';");
        dom.Bool("form.target === i").Should().BeTrue();
        dom.Text("form.getAttribute('target')").Should().Be("frame");
    }

    [Test]
    public void AnOwnPropertyIsAnsweredBeforeAControlThatIsAddedLater()
    {
        using var dom = Create();

        dom.Execute("""
            var read = () => form.fresh, inherited = Object.create(form), readInherited = () => inherited.fresh;
            var seen = [], note = () => seen.push([read(), readInherited()].map(v => v === i ? 'control' : String(v)).join('/'));
            note(); note();
            form.fresh = 5; note(); note();
            i.name = 'fresh'; note(); note();
            seen.push(delete form.fresh); note(); note();
            i.name = 'other'; i.removeAttribute('id'); note();
            """);

        // The last read is the form's past names map: the name was read while the control had it.
        dom.Text("seen.join(' ')").Should().Be(
            "undefined/undefined undefined/undefined 5/5 5/5 5/5 5/5 true control/control control/control control/control");
    }

    [Test]
    public void AnOwnPropertyKeepsItsPlaceAndItsEnumerability()
    {
        using var dom = Create();

        dom.Execute("form.fresh = 5; form.last = 6; i.name = 'fresh';");
        dom.Text("Object.getOwnPropertyNames(form).join()").Should().Be("0,i,fresh,last");
        dom.Text("Object.keys(form).join()").Should().Be("0,fresh,last");
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-defineownproperty: a form is
    /// <c>[LegacyOverrideBuiltIns]</c>, so the definition of a supported name is refused even while an own property hides it.
    /// </summary>
    [Test]
    public void ADefinitionOfASupportedNameIsRefused()
    {
        using var dom = Create();

        dom.Text("attempt(() => Object.defineProperty(form, 'late', { value: 5 }))").Should().Be("TypeError");
        dom.Text("['late', 'i', '0', '7'].map(key => Reflect.defineProperty(form, key, { value: 5, configurable: true })).join()")
            .Should().Be("false,false,false,false");
        dom.Bool("form.late === i && form.i === i && form[0] === i && form[7] === undefined").Should().BeTrue();

        dom.Execute("form.fresh = 5; i.name = 'fresh'; form.fresh = 6;");
        dom.Text("[form.fresh, Reflect.set(form, 'fresh', 7), Reflect.defineProperty(form, 'fresh', { value: 8 }), form.fresh].join()")
            .Should().Be("5,false,false,5");

        // No control has these.
        dom.Text("[Reflect.defineProperty(form, 'free', { value: 1 }), Reflect.defineProperty(form, Symbol.for('late'), { value: 2 }), form.free, form[Symbol.for('late')]].join()")
            .Should().Be("true,true,1,2");
    }

    /// <summary>https://webidl.spec.whatwg.org/#legacy-platform-object-delete, for an interface without a deleter.</summary>
    [Test]
    public void ADeletionOfAVisibleNameOrIndexIsRefused()
    {
        using var dom = Create();

        dom.Text("['late', '0', '7', 'absent'].map(key => attempt(() => { 'use strict'; return delete form[key]; })).join()")
            .Should().Be("TypeError,TypeError,true,true");
        dom.Text("[delete form.late, Reflect.deleteProperty(form, 'late'), delete form[0]].join()").Should().Be("false,false,false");
        dom.Bool("form.late === i && form[0] === i").Should().BeTrue();

        // A property that cannot be deleted goes on hiding the control.
        dom.Execute("Object.defineProperty(form, 'fresh', { value: 5 }); i.name = 'fresh';");
        dom.Text("[delete form.fresh, form.fresh].join()").Should().Be("false,5");
    }

    /// <summary>
    /// Compares the form with a model that asks for its supported names with a walk of the whole tree, while own
    /// properties and controls that share their names come and go. The reads belong to one place in the source for each
    /// name, so a cache or the form's set of names that goes stale answers here.
    /// </summary>
    [TestCaseSource(nameof(Seeds))]
    public void NoSequenceOfChangesConfusesAnOwnPropertyWithAControl(int seed)
    {
        using var dom = Create();
        dom.Execute("""
            var other = document.getElementById('other');
            var names = ['late', 'fresh', 'submit', 'reset'];
            var reads = names.map(name => new Function('return form.' + name));
            var writes = names.map(name => new Function('value', 'form.' + name + ' = value;'));
            var state = () => names.map((name, n) => {
                var value = reads[n]();
                return typeof value === 'number' ? value : value instanceof Node || value instanceof NodeList ? 'control' : typeof value;
            }).join() + '|' + Object.getOwnPropertyNames(form).filter(key => !/^\d/.test(key)).sort().join()
                + '|' + Object.keys(form).filter(key => !/^\d/.test(key)).sort().join();
            """);

        string[] names = ["late", "fresh", "submit", "reset"];
        var realm = DomRealm.Of(dom.Engine);
        var controls = DomFormControlsCollection.Of(realm, DomDocumentReads.ById(realm, dom.Document, "f")!);
        var random = new Random(seed);
        var own = new Dictionary<string, int>(StringComparer.Ordinal);

        for (var step = 1; step <= 150; step++)
        {
            var n = random.Next(names.Length);
            var name = names[n];
            var supported = controls.FormNames(realm).Contains(name);
            string action;
            string? expected = null;
            switch (random.Next(9))
            {
                case 0:
                    action = $"var input = document.createElement('input'); input.name = '{name}'; form.append(input);";
                    break;
                case 1:
                    action = $"var control = form[{random.Next(3)}]; if (control) control.name = '{name}';";
                    break;
                case 2:
                    action = $"var control = form[{random.Next(3)}]; if (control) control.id = '{name}';";
                    break;
                case 3:
                    action = $"var control = form[{random.Next(3)}]; if (control) control.remove();";
                    break;
                case 4:
                    action = $"var control = form[{random.Next(3)}]; if (control) other.append(control);";
                    break;
                case 5:
                    action = "if (other.length) form.append(other[0]);";
                    break;
                case 6:
                    action = $"writes[{n}]({step});";
                    if (!supported) own[name] = step;
                    break;
                case 7:
                    action = $"Reflect.defineProperty(form, '{name}', {{ value: {step}, writable: true, enumerable: true, configurable: true }})";
                    expected = supported ? "false" : "true";
                    if (!supported) own[name] = step;
                    break;
                default:
                    action = $"delete form['{name}']";
                    expected = own.Remove(name) || !supported ? "true" : "false";
                    break;
            }

            var because = $"seed {seed}, step {step}: {action}";
            var result = dom.Evaluate(action);
            if (expected is not null) result.ToString().Should().Be(expected, because);

            var now = controls.FormNames(realm);
            var values = names.Select(candidate =>
                own.TryGetValue(candidate, out var value) ? value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : now.Contains(candidate) ? "control"
                : candidate is "submit" or "reset" ? "function" : "undefined");
            dom.Text("state()").Should().Be(string.Join(",", values)
                + "|" + string.Join(",", now.Union(own.Keys).Order(StringComparer.Ordinal))
                + "|" + string.Join(",", own.Keys.Order(StringComparer.Ordinal)), because);
        }
    }

    private static IEnumerable<int> Seeds() => Enumerable.Range(1, 20);

    /// <summary>
    /// A select supports indices and no names. Its indexed setter is the subject of <see cref="SelectIndexedSetterTests"/>.
    /// </summary>
    [Test]
    public void ASelectAnswersOnlyIndices()
    {
        using var dom = DomTestFixture.Create("<select id=s><option id=o value=late>A</option></select>");
        dom.Execute("var select = document.getElementById('s'), o = Object.create(select);");

        dom.Text("Object.keys(select).join()").Should().Be("0");
        dom.Text("[Reflect.set(o, 'late', 1), o.late].join()").Should().Be("true,1");
        dom.Text("[Reflect.set(select, 'late', 5), select.late, Object.keys(select).join('+'), delete select.late, select.late].join()")
            .Should().Be("true,5,0+late,true,");
        dom.Text("[delete select[0], select[0].id].join()").Should().Be("false,o");
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-preventextensions: the object stays extensible, and an attempt
    /// to freeze or to seal it changes nothing on the way. A freeze that went on would define each index without a value,
    /// which removes an option from an object that has an indexed setter.
    /// </summary>
    [TestCase("document", TestName = "Document stays extensible")]
    [TestCase("document.getElementById('f')", TestName = "HTMLFormElement stays extensible")]
    [TestCase("document.getElementById('s')", TestName = "HTMLSelectElement stays extensible")]
    [TestCase("document.getElementById('s').options", TestName = "HTMLOptionsCollection stays extensible")]
    [TestCase("document.getElementById('s').selectedOptions", TestName = "HTMLCollection of the selected options stays extensible")]
    [TestCase("document.getElementById('f').elements", TestName = "HTMLFormControlsCollection stays extensible")]
    [TestCase("document.getElementsByTagName('option')", TestName = "HTMLCollection stays extensible")]
    [TestCase("document.getElementsByTagName('missing')", TestName = "Empty HTMLCollection stays extensible")]
    [TestCase("document.all", TestName = "HTMLAllCollection stays extensible")]
    [TestCase("document.body.childNodes", TestName = "NodeList stays extensible")]
    [TestCase("document.querySelectorAll('option')", TestName = "Static NodeList stays extensible")]
    [TestCase("document.getElementById('f').attributes", TestName = "NamedNodeMap stays extensible")]
    [TestCase("document.getElementById('f').classList", TestName = "DOMTokenList stays extensible")]
    public void TheObjectStaysExtensible(string expression)
    {
        using var dom = DomTestFixture.Create(
            "<form id=f class=c><input name=late></form><select id=s><option>A<option>B<option>C</select>");
        dom.Execute($$"""
            var target = {{expression}}, html = document.body.innerHTML;
            var attempt = action => { try { return String(action()); } catch (e) { return e.name; } };
            target.own = 1;
            var state = () => JSON.stringify(Object.getOwnPropertyNames(target).map(key => {
                var d = Object.getOwnPropertyDescriptor(target, key);
                return [key, d.writable, d.enumerable, d.configurable];
            }));
            var before = state();
            """);

        dom.Execute("var outcome = ['freeze', 'seal', 'preventExtensions'].map(name => attempt(() => Object[name](target))).join();");
        dom.Text("document.body.innerHTML").Should().Be(dom.Text("html"));
        dom.Text("outcome").Should().Be("TypeError,TypeError,TypeError");
        dom.Text("[Reflect.preventExtensions(target), Object.isExtensible(target), Object.isSealed(target), Object.isFrozen(target)].join()")
            .Should().Be("false,true,false,false");
        dom.Text("state()").Should().Be(dom.Text("before"));
        dom.Text("target.own = 2; target.more = 3; [target.own, target.more].join()").Should().Be("2,3");
    }

    /// <summary>
    /// Whether the names of an object enumerate is a matter of its interface:
    /// https://webidl.spec.whatwg.org/#LegacyUnenumerableNamedProperties.
    /// </summary>
    [TestCase("document", "pic", true, TestName = "Document")]
    [TestCase("document.getElementById('f')", "late", false, TestName = "HTMLFormElement")]
    [TestCase("document.getElementById('f').elements", "late", false, TestName = "HTMLFormControlsCollection")]
    [TestCase("document.getElementsByTagName('input')", "late", false, TestName = "HTMLCollection")]
    [TestCase("document.getElementById('s').options", "o", false, TestName = "HTMLOptionsCollection")]
    [TestCase("document.all", "o", false, TestName = "HTMLAllCollection")]
    [TestCase("document.getElementById('d').attributes", "late", false, TestName = "NamedNodeMap")]
    [TestCase("Object.getPrototypeOf(Window.prototype)", "o", false, TestName = "Window")]
    [TestCase("document.getElementById('d').dataset", "late", true, TestName = "DOMStringMap")]
    public async Task TheInterfaceDecidesWhetherNamesEnumerate(string target, string name, bool enumerable)
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><form id=f><input name=late></form><select id=s><option id=o></select><div id=d late data-late></div><img name=pic>");

        (await page.EvaluateAsync<string>($$"""
            (() => {
                const target = {{target}};
                const seen = [];
                for (const key in target) seen.push(key);
                return [Object.getOwnPropertyDescriptor(target, '{{name}}')?.enumerable, seen.includes('{{name}}'), Object.keys(target).includes('{{name}}')].join();
            })()
            """)).Should().Be(enumerable ? "true,true,true" : "false,false,false");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>
    /// The index of a frame is a name of the named properties object like any other, as
    /// <c>webidl/ecmascript-binding/window-named-properties-object.html</c> expects.
    /// </summary>
    [Test]
    public async Task TheIndexOfAFrameDoesNotEnumerateOnTheNamedPropertiesObject()
    {
        await using var browser = new Browser();
        var page = await browser.NewPageAsync();
        await page.SetContentAsync("<!doctype html><iframe name=0></iframe>");

        (await page.EvaluateAsync<string>("""
            (() => {
                const properties = Object.getPrototypeOf(Window.prototype);
                const d = Object.getOwnPropertyDescriptor(properties, '0');
                return [d.value === document.querySelector('iframe').contentWindow, window[0] === d.value, d.writable, d.enumerable, d.configurable].join();
            })()
            """)).Should().Be("true,true,true,false,true");
        page.Errors.Should().BeEmpty();
    }

    /// <summary>The other read-only names: an object that inherits them creates its own property.</summary>
    [TestCase("document.getElementById('d').attributes")]
    [TestCase("document.getElementsByTagName('input')")]
    [TestCase("document.getElementById('f').elements")]
    public void AnAssignmentThroughAnObjectThatInheritsFromACollectionCreatesThePropertyThere(string target)
    {
        using var dom = DomTestFixture.Create("<form id=f><input name=late></form><div id=d late></div>");
        dom.Execute($"var target = {target}, o = Object.create(target);");

        dom.Text("[typeof target.late, Reflect.set(o, 'late', 1), o.late, typeof target.late].join()").Should().Be("object,true,1,object");
        dom.Text("[Reflect.set(target, 'late', 1), typeof target.late].join()").Should().Be("false,object");
    }

    private static DomTestFixture Create()
    {
        var dom = DomTestFixture.Create(Page);
        dom.Execute(Setup);
        return dom;
    }
}
