namespace Jint.Tests.Browser.Dom;

/// <summary>
/// https://webidl.spec.whatwg.org/#dfn-named-property-visibility for the collections of elements. None of their interfaces
/// is <c>[LegacyOverrideBuiltIns]</c>, so a member of the prototype chain hides an element of the same name. The attributes
/// follow the same rule in <see cref="NamedNodeMapVisibilityTests"/>, and a form the opposite one.
/// </summary>
[TestFixture("document.getElementsByTagName('span')")]
[TestFixture("document.getElementById('f').elements")]
[TestFixture("document.getElementById('s').options")]
[TestFixture("document.all")]
public sealed class CollectionNameVisibilityTests(string collection)
{
    /// <summary>One element per collection, which all of them find by its id.</summary>
    private DomTestFixture Create(string id)
    {
        var tag = collection.Contains("span", StringComparison.Ordinal) ? "span"
            : collection.Contains("options", StringComparison.Ordinal) ? "option" : "input";
        var element = $"<{tag} id={id}></{tag}>";
        var dom = DomTestFixture.Create(tag switch
        {
            "option" => $"<select id=s>{element}</select>",
            "input" => $"<form id=f>{element}</form>",
            _ => element,
        });
        dom.Execute($$"""
            var list = {{collection}}, element = document.getElementById('{{id}}');
            var listed = name => Object.getOwnPropertyNames(list).includes(name);
            """);
        return dom;
    }

    [TestCase("item")]
    [TestCase("namedItem")]
    [TestCase("toString")]
    [TestCase("hasOwnProperty")]
    [TestCase("constructor")]
    public void AMemberOfThePrototypeWins(string name)
    {
        using var dom = Create(name);

        dom.Text($"[typeof list.{name}, Object.hasOwn(list, '{name}'), String(Object.getOwnPropertyDescriptor(list, '{name}')), listed('{name}'), '{name}' in list].join()")
            .Should().Be("function,false,undefined,false,true");
        dom.Bool($"list.namedItem('{name}') === element && Array.prototype.includes.call(list, element)").Should().BeTrue("the operation does not ask for visibility");
    }

    [Test]
    public void ALengthStaysTheNumberOfElements()
    {
        using var dom = Create("length");

        dom.Bool("typeof list.length === 'number' && list.length === Array.from(list).length && !listed('length')").Should().BeTrue();
    }

    [Test]
    public void APropertyAddedToThePrototypeHidesTheNameUntilItIsDeleted()
    {
        using var dom = Create("late");

        dom.Execute("var proto = Object.getPrototypeOf(list), seen = []; var look = () => seen.push(list.late === element, listed('late'), Object.hasOwn(list, 'late'));");
        dom.Execute("look(); var reads = 0; Object.defineProperty(proto, 'late', { configurable: true, get() { reads++; return 'proto'; } }); look();");
        dom.Text("[reads, list.late, reads].join()").Should().Be("1,proto,2", "the lookup reads the value, and no question about the name does");
        dom.Execute("delete proto.late; look(); Object.prototype.late = 1; look(); delete Object.prototype.late; look();");
        dom.Text("seen.join()").Should().Be("true,true,true,false,false,false,true,true,true,false,false,false,true,true,true");
    }

    [Test]
    public void WithoutAPrototypeEveryNameIsVisible()
    {
        using var dom = Create("item");

        dom.Bool("Object.setPrototypeOf(list, null); list.item === element && listed('item')").Should().BeTrue();
    }

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-defineownproperty, step 2.2.1 asks whether the name is supported,
    /// not whether it is visible.
    /// </summary>
    [Test]
    public void AHiddenNameTakesNoPropertyOfItsOwn()
    {
        using var dom = Create("item");

        dom.Text("[Reflect.defineProperty(list, 'item', { value: 1, configurable: true }), Reflect.set(list, 'item', 1), typeof list.item, Object.hasOwn(list, 'item')].join()")
            .Should().Be("false,false,function,false");
        dom.Text("[Reflect.defineProperty(list, 'other', { value: 1, configurable: true }), list.other].join()").Should().Be("true,1");
    }

    [Test]
    public void APropertyOfItsOwnHidesALaterElement()
    {
        using var dom = Create("first");

        dom.Execute("list.late = 'own'; element.id = 'late';");
        dom.Text("[list.late, list.namedItem('late') === element, listed('late'), Reflect.set(list, 'late', 'again'), list.late, delete list.late, list.late === element].join()")
            .Should().Be("own,true,true,true,again,true,true");
    }

    /// <summary>
    /// Step 1 asks whether the name is supported before step 5 asks the prototypes. A page sees the order when a prototype is
    /// a proxy: no trap runs for a name that no element has, and an element that leaves in the trap is not found after it.
    /// Host-contract verification repeats each read, so the test looks at the names and not at the number of the calls.
    /// </summary>
    [Test]
    public void AProxyInThePrototypeChainIsAskedOnlyAboutASupportedName()
    {
        using var dom = Create("late");
        dom.Execute("""
            var asked = new Set(), leave = false;
            Object.setPrototypeOf(list, new Proxy(Object.create(null), {
                getOwnPropertyDescriptor(target, name) { asked.add(name); if (leave) element.removeAttribute('id'); return undefined; }
            }));
            """);

        dom.Text("[Object.hasOwn(list, 'missing'), asked.size, list.late === element, [...asked].join('+')].join()").Should().Be("false,0,true,late");
        dom.Text("asked.clear(); leave = true; [list.late, [...asked].join('+')].map(String).join()").Should().Be("undefined,late");
    }
}
