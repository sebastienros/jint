#nullable enable

using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A host parameter typed as one kind of <see cref="JsValue"/> takes its argument as it is, so nothing converts another
/// kind to it. That argument is refused like one that does not convert: with a <c>TypeError</c> script can catch, and
/// not with the CLR exception of the invocation.
/// </summary>
public class HostJsValueParameterTests
{
    private const string Refused = "true TypeError: No public methods with the specified arguments were found.";

    /// <summary>Every method is registered as a delegate too, so that one call can be made both ways.</summary>
    private sealed class Typed
    {
        public string Text(JsString value) => "text " + value;

        public string Number(JsNumber value) => "number " + value;

        public string Bag(ObjectInstance value) => "object " + value.Get("a");

        public string Callback(Function value) => "function " + value.Call(1);

        public string List(JsArray value) => "array " + value.Length;

        public string Any(JsValue value) => "any " + value;

        public string Two(JsString first, JsNumber second) => "two " + first + second;

        public string Three(int first, JsValue second, JsString third) => "three " + first + second + third;

        public string Rest(JsString first, params JsValue[] others) => "rest " + first + others.Length;

        public Engine Register(Engine engine) => engine
            .SetValue("host", this)
            .SetValue("Text", new Func<JsString, string>(Text))
            .SetValue("Number", new Func<JsNumber, string>(Number))
            .SetValue("Bag", new Func<ObjectInstance, string>(Bag))
            .SetValue("Callback", new Func<Function, string>(Callback))
            .SetValue("List", new Func<JsArray, string>(List))
            .SetValue("Any", new Func<JsValue, string>(Any))
            .SetValue("Two", new Func<JsString, JsNumber, string>(Two))
            .SetValue("Three", new Func<int, JsValue, JsString, string>(Three))
            .SetValue("Rest", new Func<JsString, JsValue[], string>(Rest));
    }

    private static string Outcome(Engine engine, string expression) => engine
        .Evaluate($"try {{ {expression} }} catch (e) {{ (e instanceof TypeError) + ' ' + e }}")
        .AsString();

    [TestCase("Text(1)")]
    [TestCase("Text(null)")]
    [TestCase("Text(undefined)")]
    [TestCase("Text({})")]
    [TestCase("Text(new String('a'))")]
    [TestCase("Number('1')")]
    [TestCase("Bag('a')")]
    [TestCase("Bag(null)")]
    [TestCase("Callback({})")]
    [TestCase("List({ length: 1 })")]
    [TestCase("Two(1, 1)")]
    [TestCase("Two('a', 'b')")]
    [TestCase("Three(1, 2, 3)")]
    [TestCase("Rest(1, 2, 3)")]
    public void AnotherKindOfValueIsATypeError(string call)
    {
        foreach (var catchClrExceptions in new[] { false, true })
        {
            var engine = new Typed().Register(new Engine(options =>
            {
                if (catchClrExceptions)
                {
                    options.CatchClrExceptions();
                }
            }));

            Outcome(engine, call).Should().Be(Refused);
            Outcome(engine, "host." + call).Should().Be(Refused);
        }
    }

    [TestCase("Text('a')", "text a")]
    [TestCase("Number(1.5)", "number 1.5")]
    [TestCase("Bag({ a: 1 })", "object 1")]
    [TestCase("Bag(Object.assign([], { a: 2 }))", "object 2")]
    [TestCase("Callback(x => x + 1)", "function 2")]
    [TestCase("List([1, 2])", "array 2")]
    [TestCase("Any(undefined)", "any undefined")]
    [TestCase("Any(null)", "any null")]
    [TestCase("Any('a')", "any a")]
    [TestCase("Two('a', 1)", "two a1")]
    [TestCase("Three(1, null, 'c')", "three 1nullc")]
    [TestCase("Rest('a')", "rest a0")]
    [TestCase("Rest('a', 1, null)", "rest a2")]
    public void AValueOfTheKindReachesTheHost(string call, string expected)
    {
        var engine = new Typed().Register(new Engine());

        Outcome(engine, call).Should().Be(expected);
        Outcome(engine, "host." + call).Should().Be(expected);
    }

    [Test]
    public void AWarmedSiteRefusesAsAColdOneDoes()
    {
        var engine = new Typed().Register(new Engine());
        engine.Execute("""
            function one(f, v) { try { return f(v); } catch (e) { return e.name; } }
            function two(f, a, b) { try { return f(a, b); } catch (e) { return e.name; } }
            function oneOfHost(v) { try { return host.Text(v); } catch (e) { return e.name; } }
            for (var i = 0; i < 5; i++) { one(Text, 'a'); two(Two, 'a', 1); oneOfHost('a'); }
            """);

        engine.Evaluate("[one(Text, 'a'), one(Text, 1), one(Text, 'b')].join()").AsString()
            .Should().Be("text a,TypeError,text b");
        engine.Evaluate("[two(Two, 'a', 1), two(Two, 1, 1), two(Two, 'a', 'b'), two(Two, 'b', 2)].join()").AsString()
            .Should().Be("two a1,TypeError,TypeError,two b2");
        engine.Evaluate("[oneOfHost('a'), oneOfHost(1), oneOfHost('b')].join()").AsString()
            .Should().Be("text a,TypeError,text b");
    }

    [Test]
    public void TheHostCanTellWhatWasRefused()
    {
        ClrResolutionErrorInfo? info = null;
        var engine = new Typed().Register(new Engine(options =>
            options.Interop.ClrResolutionErrorDecorator = (_, _, resolution) => info = resolution));

        foreach (var call in new[] { "Text(1)", "host.Text(1)" })
        {
            info = null;
            var exception = Invoking(() => engine.Execute(call)).Should().ThrowExactly<JavaScriptException>().Which;

            JintException.TryGetClrType(exception, out var type).Should().BeTrue();
            type.Should().Be(typeof(Typed));
            info!.CandidateSignatures.Should().Equal("Text(JsString value)");
        }
    }

    public sealed class Overloaded
    {
        public Overloaded()
        {
        }

        public Overloaded(JsString value) => Made = "text " + value;

        public Overloaded(Uri? value) => Made = "uri " + (value is null ? "null" : "set");

        public string Made { get; } = "";

        public string Pick(JsString value) => "text " + value;

        public string Pick(int[]? value) => "numbers " + (value is null ? "null" : "set");

        public string Kind(JsString value) => "text";

        public string Kind(ObjectInstance value) => "object";

        public string Optional(int first, JsString? second = null) => first + " " + (second is null ? "missing" : second.ToString());

        public static string operator +(Overloaded left, JsString right) => "added " + right;

        public override string ToString() => "overloaded";
    }

    [Test]
    public void AnOverloadThatCannotTakeTheValueLeavesTheCallToTheOthers()
    {
        var engine = new Engine().SetValue("host", new Overloaded());

        Outcome(engine, "host.Pick('a')").Should().Be("text a");
        Outcome(engine, "host.Pick([1])").Should().Be("numbers set");
        // null fits the array and is no string, though both parameters are of a reference type
        Outcome(engine, "host.Pick(null)").Should().Be("numbers null");

        Outcome(engine, "host.Kind('a')").Should().Be("text");
        Outcome(engine, "host.Kind({})").Should().Be("object");
        Outcome(engine, "host.Kind(1)").Should().Be(Refused);
        Outcome(engine, "host.Kind(null)").Should().Be(Refused);
    }

    [Test]
    public void AnOptionalParameterMayStillBeLeftOut()
    {
        var engine = new Engine().SetValue("host", new Overloaded());

        Outcome(engine, "host.Optional(1)").Should().Be("1 missing");
        Outcome(engine, "host.Optional(1, 'a')").Should().Be("1 a");
        Outcome(engine, "host.Optional(1, 2)").Should().Be(Refused);
    }

    [Test]
    public void AConstructorThatCannotTakeTheValueLeavesTheCallToTheOthers()
    {
        var engine = new Engine();
        engine.SetValue("Overloaded", TypeReference.CreateTypeReference<Overloaded>(engine));

        Outcome(engine, "new Overloaded('a').Made").Should().Be("text a");
        Outcome(engine, "new Overloaded(null).Made").Should().Be("uri null");
        Outcome(engine, "new Overloaded(1).Made")
            .Should().Be("true TypeError: Could not resolve a constructor for the specified arguments.");
    }

    public sealed class WithOptional
    {
        public WithOptional(int first, JsString? second = null, ObjectInstance? third = null, JsValue? fourth = null, int fifth = 5)
            => Made = $"{first} {second?.ToString() ?? "missing"} {(third is null ? "missing" : "object")} {fourth?.ToString() ?? "missing"} {fifth}";

        public string Made { get; }
    }

    [Test]
    public void AConstructorMayBeCalledWithoutItsOptionalParameters()
    {
        var engine = new Engine();
        engine.SetValue("WithOptional", TypeReference.CreateTypeReference<WithOptional>(engine));

        // a parameter typed JsValue gets the JavaScript null, which it can hold
        Outcome(engine, "new WithOptional(1).Made").Should().Be("1 missing missing null 5");
        Outcome(engine, "new WithOptional(1, 'a').Made").Should().Be("1 a missing null 5");
        Outcome(engine, "new WithOptional(1, 'a', {}).Made").Should().Be("1 a object null 5");
        Outcome(engine, "new WithOptional(1, 'a', {}, 'b', 6).Made").Should().Be("1 a object b 6");
        Outcome(engine, "new (class extends WithOptional { constructor() { super(2); } })().Made").Should().Be("2 missing missing null 5");

        const string RefusedConstructor = "true TypeError: Could not resolve a constructor for the specified arguments.";
        Outcome(engine, "new WithOptional(1, 2).Made").Should().Be(RefusedConstructor);
        Outcome(engine, "new WithOptional(1, null, {}).Made").Should().Be(RefusedConstructor);
    }

    [Test]
    public void AnOperatorThatCannotTakeTheValueLeavesItToTheLanguage()
    {
        var engine = new Engine(options => options.Interop.AllowOperatorOverloading = true).SetValue("host", new Overloaded());

        Outcome(engine, "host + 'a'").Should().Be("added a");
        Outcome(engine, "host + null").Should().Be("overloadednull");
        Outcome(engine, "host + 1").Should().Be("overloaded1");
    }

    [Test]
    public void TheParameterOfTheDelegateCountsAndNotTheOneOfTheMethodBehindIt()
    {
        // C# lets the parameter of the method be a base type of the delegate's
        static string Kind(JsValue value) => value.Type.ToString();
        var engine = new Engine().SetValue("kind", new Func<JsString, string>(Kind));

        Outcome(engine, "kind('a')").Should().Be("String");
        Outcome(engine, "kind(1)").Should().Be(Refused);
    }
}
