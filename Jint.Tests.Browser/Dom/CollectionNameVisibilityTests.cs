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
    /// <summary>An element for each id, which every collection finds by it. <c>element</c> is the first one.</summary>
    private DomTestFixture Create(params string[] ids)
    {
        var tag = collection.Contains("span", StringComparison.Ordinal) ? "span"
            : collection.Contains("options", StringComparison.Ordinal) ? "option" : "input";
        var elements = string.Concat(ids.Select(id => $"<{tag} id={id}></{tag}>"));
        var dom = DomTestFixture.Create(tag switch
        {
            "option" => $"<select id=s>{elements}</select>",
            "input" => $"<form id=f>{elements}</form>",
            _ => elements,
        });
        dom.Execute($$"""
            var list = {{collection}}, element = document.getElementById('{{ids[0]}}');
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

    private const string RemoveIt = "document.getElementById(name).remove()";
    private const string MoveIt = "parent.append(document.getElementById(name))";
    private const string AddOne = "parent.append(Object.assign(element.cloneNode(), { id: 'added' + calls }))";

    /// <summary>
    /// A proxy among the prototypes, whose trap changes the tree when it is asked about one of the elements. It stops after
    /// 50 calls, so that a walk that meets what the trap adds fails the test and does not hang it.
    /// </summary>
    private static void ChangeTheTreeInATrap(DomTestFixture dom, string change) => dom.Execute($$"""
        var parent = element.parentNode, calls = 0;
        Object.setPrototypeOf(list, new Proxy(Object.create(null), {
            getOwnPropertyDescriptor(target, name) {
                if (document.getElementById(name)?.localName === element.localName && ++calls <= 50) {{change}};
                return undefined;
            }
        }));
        """);

    /// <summary>
    /// https://webidl.spec.whatwg.org/#legacy-platform-object-ownpropertykeys, step 3 filters the supported names. The filter
    /// can run script, so it comes after the walk that collects them.
    /// </summary>
    [TestCase(RemoveIt)]
    [TestCase(MoveIt)]
    [TestCase(AddOne)]
    public void ATrapThatChangesTheTreeDoesNotChangeTheListOfTheKeys(string change)
    {
        if (change == RemoveIt && Jint.Runtime.HostContractVerification.Enabled)
        {
            Assert.Ignore("Verification reads each listed name again, and the trap has removed its element.");
        }

        using var dom = Create("a", "b", "c");
        dom.Execute("var before = Reflect.ownKeys(list).join();");
        ChangeTheTreeInATrap(dom, change);

        dom.Execute("var after = Reflect.ownKeys(list).join();");

        dom.Text("after").Should().Be(dom.Text("before")).And.EndWith("a,b,c");
        dom.Number("calls").Should().BeGreaterThanOrEqualTo(3);
    }

    /// <summary>Step 1 of the visibility algorithm: a name that is not supported any more when its turn comes is not visible.</summary>
    [Test]
    public void ANameThatAnEarlierTrapTookAwayIsNotListed()
    {
        using var dom = Create("a", "b", "c");
        ChangeTheTreeInATrap(dom, "document.getElementById('b')?.remove()");

        dom.Bool("var keys = Reflect.ownKeys(list); keys.includes('a') && !keys.includes('b') && keys.includes('c')").Should().BeTrue();
    }

    /// <summary>The questions about one name ask the prototypes between two walks and not inside one.</summary>
    [TestCase(RemoveIt, "undefined,false,false,undefined,true,false")]
    [TestCase(MoveIt, "element,true,true,element,false,false")]
    [TestCase(AddOne, "element,true,true,element,false,false")]
    public void ATrapThatChangesTheTreeDoesNotDisturbAReadOfAName(string change, string expected)
    {
        string[] questions =
        [
            "list[name] && 'element'", "name in list", "Object.hasOwn(list, name)",
            "Object.getOwnPropertyDescriptor(list, name)?.value && 'element'", "Reflect.deleteProperty(list, name)",
            "Reflect.defineProperty(list, name, { value: 1, configurable: true })",
        ];

        var answers = questions.Select(question =>
        {
            using var dom = Create("a", "b", "c");
            ChangeTheTreeInATrap(dom, change);
            return dom.Text($"var name = 'b'; String({question})");
        });

        string.Join(',', answers).Should().Be(expected);
    }
}
