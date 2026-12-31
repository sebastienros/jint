using Jint.Native;
using Jint.Runtime;
using Expression = System.Linq.Expressions.Expression;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Behaviour contract for host delegates registered through <see cref="Engine.SetValue(string, Delegate)"/>.
/// The wrapper caches signature metadata per target and delegate type and offers an arity-specialized lane, so
/// these cover the arities, the params/optional shapes, return-type handling, exception propagation and
/// cross-engine reuse that those two mechanisms must leave untouched.
/// </summary>
public class HostDelegateTests
{
    private static int Sum(params int[] values)
    {
        var total = 0;
        foreach (var value in values)
        {
            total += value;
        }
        return total;
    }

    private static string Join(string separator, params object[] parts) => string.Join(separator, parts);

    [Test]
    public void ZeroArgumentDelegate()
    {
        var engine = new Engine();
        engine.SetValue("f", new Func<string>(() => "zero"));

        engine.Evaluate("f()").AsString().Should().Be("zero");
        // extra JavaScript arguments are ignored
        engine.Evaluate("f(1, 2)").AsString().Should().Be("zero");
    }

    [Test]
    public void SingleArgumentDelegate()
    {
        var engine = new Engine();
        engine.SetValue("f", new Func<int, int>(x => x * 2));

        engine.Evaluate("f(21)").AsNumber().Should().Be(42);
        // repeated evaluation of one call site so the call-site fast lane is engaged
        engine.Evaluate("var total = 0; for (var i = 0; i < 10; i++) { total += f(i); } total")
            .AsNumber().Should().Be(90);
    }

    [Test]
    public void TwoAndThreeArgumentDelegates()
    {
        var engine = new Engine();
        engine.SetValue("two", new Func<int, int, int>((a, b) => a - b));
        engine.SetValue("three", new Func<int, int, int, string>((a, b, c) => $"{a}/{b}/{c}"));

        engine.Evaluate("two(10, 4)").AsNumber().Should().Be(6);
        engine.Evaluate("three(1, 2, 3)").AsString().Should().Be("1/2/3");
    }

    [Test]
    public void OverSuppliedArgumentsAreIgnored()
    {
        var engine = new Engine();
        engine.SetValue("f", new Func<int, int>(x => x + 1));

        engine.Evaluate("f(1, 99, 100)").AsNumber().Should().Be(2);
    }

    [Test]
    public void UnderSuppliedArgumentsGetClrDefaults()
    {
        var engine = new Engine();
        engine.SetValue("num", new Func<int, int>(x => x + 1));
        engine.SetValue("str", new Func<string, bool>(s => s is null));
        engine.SetValue("two", new Func<int, int, string>((a, b) => $"{a}/{b}"));

        // a missing value-type argument becomes default(T), a missing reference-type argument null
        engine.Evaluate("num()").AsNumber().Should().Be(1);
        engine.Evaluate("str()").AsBoolean().Should().BeTrue();
        engine.Evaluate("two(7)").AsString().Should().Be("7/0");
    }

    [Test]
    public void OptionalClrParametersAreNotSubstituted()
    {
        // A delegate over a method with an optional parameter is still bound positionally: the elided
        // argument gets default(T), not the declared default. This also pins the arity guard on the
        // fast-call lane, which must decline when there are fewer arguments than parameters.
        var engine = new Engine();
        engine.SetValue("f", new Func<int, int, string>(WithOptional));

        engine.Evaluate("f(1, 2)").AsString().Should().Be("1/2");
        engine.Evaluate("f(1)").AsString().Should().Be("1/0");
        engine.Evaluate("var r = ''; for (var i = 0; i < 5; i++) { r = f(i); } r")
            .AsString().Should().Be("4/0");

        static string WithOptional(int a, int b = 5) => $"{a}/{b}";
    }

    [Test]
    public void ParamsArrayDelegate()
    {
        var engine = new Engine();
        engine.SetValue("sum", new Func<int[], int>(Sum));

        engine.Evaluate("sum()").AsNumber().Should().Be(0);
        engine.Evaluate("sum(1)").AsNumber().Should().Be(1);
        engine.Evaluate("sum(1, 2, 3, 4)").AsNumber().Should().Be(10);
    }

    [Test]
    public void ParamsArrayDelegateWithLeadingParameter()
    {
        var engine = new Engine();
        engine.SetValue("join", new Func<string, object[], string>(Join));

        engine.Evaluate("join('-')").AsString().Should().Be("");
        engine.Evaluate("join('-', 'a', 'b', 'c')").AsString().Should().Be("a-b-c");
    }

    private static string Describe(params JsValue[] values)
    {
        var parts = new List<string>();
        foreach (var value in values)
        {
            parts.Add(value.Type.ToString());
        }
        return string.Join(",", parts);
    }

    [Test]
    public void ParamsJsValueArrayDelegatePassesEveryArgumentThrough()
    {
        // A `params JsValue[]` tail is the one params shape whose elements need no conversion at all, so
        // it is built as the typed array it already is. Every value kind has to survive that unchanged.
        var engine = new Engine();
        engine.SetValue("describe", new Func<JsValue[], string>(Describe));

        engine.Evaluate("describe()").AsString().Should().Be("");
        engine.Evaluate("describe(1)").AsString().Should().Be("Number");
        engine.Evaluate("describe('a', 1, true, null, undefined, {}, [])").AsString()
            .Should().Be("String,Number,Boolean,Null,Undefined,Object,Object");
        // repeated evaluation of one call site, so a warmed site is covered too
        engine.Evaluate("function f() { return describe('a', 1); } f(); f(); f()").AsString()
            .Should().Be("String,Number");
    }

    [Test]
    public void ValueReferenceAndVoidReturnTypes()
    {
        var engine = new Engine();
        var sideEffects = new List<int>();

        engine.SetValue("valueReturn", new Func<double>(() => 1.5));
        engine.SetValue("referenceReturn", new Func<string>(() => "text"));
        engine.SetValue("objectReturn", new Func<object>(() => new Dictionary<string, object> { ["k"] = 1 }));
        engine.SetValue("voidReturn", new Action<int>(sideEffects.Add));
        engine.SetValue("voidNoArgs", new Action(() => sideEffects.Add(-1)));

        engine.Evaluate("valueReturn()").AsNumber().Should().Be(1.5);
        engine.Evaluate("referenceReturn()").AsString().Should().Be("text");
        engine.Evaluate("objectReturn().k").AsNumber().Should().Be(1);

        engine.Evaluate("voidReturn(3)").Should().Be(JsValue.Null);
        engine.Evaluate("voidNoArgs()").Should().Be(JsValue.Null);
        sideEffects.Should().Equal(3, -1);
    }

    [Test]
    public void NumericParametersOfEveryWidthBind()
    {
        // The numeric parameter shapes whose boxed representation does not simply follow from the
        // JavaScript value: a wider integral type, a floating-point one, and a nullable both with and
        // without a value.
        var engine = new Engine();
        engine.SetValue("asLong", new Func<long, string>(v => $"{v}"));
        engine.SetValue("asDouble", new Func<double, double>(v => v / 2));
        engine.SetValue("asNullable", new Func<int?, string>(v => v.HasValue ? $"{v.Value}" : "none"));

        engine.Evaluate("asLong(3)").AsString().Should().Be("3");
        engine.Evaluate("var r; for (var i = 0; i < 5; i++) { r = asLong(i); } r").AsString().Should().Be("4");
        engine.Evaluate("asDouble(9)").AsNumber().Should().Be(4.5);
        engine.Evaluate("asNullable(5)").AsString().Should().Be("5");
        engine.Evaluate("asNullable(null)").AsString().Should().Be("none");
    }

    [Test]
    public void JsValueParametersArePassedThroughUnconverted()
    {
        var engine = new Engine();
        engine.SetValue("describe", new Func<JsValue, JsValue, string>((a, b) => $"{a.Type}/{b.Type}"));

        engine.Evaluate("describe('x', 1)").AsString().Should().Be("String/Number");
        engine.Evaluate("describe(undefined, null)").AsString().Should().Be("Undefined/Null");
    }

    private sealed class Recorder
    {
        public List<object> Values { get; } = new();

        public void Record(object value) => Values.Add(value);
    }

    [Test]
    public void AVarianceRelaxedDelegateConvertsToItsOwnParameterTypes()
    {
        // Relaxed delegate binding lets the target's parameter be a base type of the delegate's own, so an
        // Action<string> can stand for a void M(object). The delegate is what gets invoked, so its signature
        // is what an argument is converted to, as for any other Action<string>.
        var recorder = new Recorder();
        var engine = new Engine();
        engine.SetValue("text", new Action<string>(recorder.Record));
        engine.SetValue("value", new Action<JsValue>(recorder.Record));
        engine.SetValue("uri", new Action<Uri>(recorder.Record));

        engine.Execute("text('ok'); text(1); value('ok'); value(1);");
        recorder.Values.Should().Equal("ok", "1", new JsString("ok"), JsNumber.Create(1));

        engine.Evaluate("try { uri(/a/) } catch (e) { e.name }").AsString().Should().Be("TypeError");
    }

    public sealed class CallbackHost
    {
        public Func<double> None;
        public Func<double, double> One;
        public Func<double, string, string> Two;
        public Func<int, int, int, int> Three;
        public Action<string> Nothing;
    }

    [Test]
    public void AScriptFunctionStoredInADelegateMemberCanBeCalledFromScript()
    {
        // The delegate that a function converts to is compiled, and its method has a Closure in front of the parameters
        // of the delegate type (sebastienros/jint#5303).
        var host = new CallbackHost();
        var engine = new Engine(options => options.Interop.AllowWrite = true);
        engine.SetValue("host", host);
        engine.Execute("""
            var seen;
            host.None = () => 7;
            host.One = x => x * 2;
            host.Two = (x, s) => s + x;
            host.Three = (a, b, c) => a * 100 + b * 10 + c;
            host.Nothing = s => { seen = s; };
            """);

        host.None().Should().Be(7);
        engine.Evaluate("host.None()").AsNumber().Should().Be(7);
        engine.Evaluate("host.None(1, 2)").AsNumber().Should().Be(7);
        engine.Evaluate("host.One(21)").AsNumber().Should().Be(42);
        engine.Evaluate("host.One()").AsNumber().Should().Be(0);
        engine.Evaluate("host.Two(1, 'a')").AsString().Should().Be("a1");
        engine.Evaluate("host.Three(1, 2, 3)").AsNumber().Should().Be(123);
        engine.Evaluate("host.Nothing('x'); seen").AsString().Should().Be("x");

        // a warmed call site takes the lane for a fixed number of arguments
        engine.Evaluate("var f = host.One, total = 0; for (var i = 0; i < 10; i++) { total += f(i); } total")
            .AsNumber().Should().Be(90);
    }

    [Test]
    public void ACompiledExpressionCanBeCalled()
    {
        var x = Expression.Parameter(typeof(int), "x");
        var y = Expression.Parameter(typeof(int), "y");
        var engine = new Engine();
        engine.SetValue("one", Expression.Lambda<Func<int>>(Expression.Constant(1)).Compile());
        engine.SetValue("negate", Expression.Lambda<Func<int, int>>(Expression.Negate(x), x).Compile());
        engine.SetValue("add", Expression.Lambda<Func<int, int, int>>(Expression.Add(x, y), x, y).Compile());

        engine.Evaluate("one() + ' ' + negate(2) + ' ' + add(3, 4)").AsString().Should().Be("1 -2 7");
    }

    [Test]
    public void ADelegateBoundToTheFirstArgumentOfAStaticMethodTakesTheOthers()
    {
        // the method group of an extension method: the method has the bound object in front
        var engine = new Engine();
        engine.SetValue("shout", new Func<string>("a".Shout));
        engine.SetValue("append", new Func<string, string>("a".Plus));
        engine.SetValue("appendAll", new Func<object[], string>("a".PlusAll));

        engine.Evaluate("shout()").AsString().Should().Be("a!");
        engine.Evaluate("append('b')").AsString().Should().Be("ab");
        engine.Evaluate("appendAll('b', 1)").AsString().Should().Be("ab1");
    }

    [Test]
    public void AnOpenInstanceDelegateTakesItsReceiverAsTheFirstArgument()
    {
        var engine = new Engine();
        engine.SetValue("len", (Func<string, int>) Delegate.CreateDelegate(
            typeof(Func<string, int>),
            typeof(string).GetProperty(nameof(string.Length))!.GetGetMethod()!));

        engine.Evaluate("len('abcd')").AsNumber().Should().Be(4);
    }

    [Test]
    public void ThrowingDelegateBubblesTheClrException()
    {
        var engine = new Engine();
        engine.SetValue("boom", new Func<int, int>(_ => throw new InvalidOperationException("host failure")));

        var exception = Invoking(() => engine.Execute("boom(1);"))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("host failure")
            .Which;

        // the original throw site is preserved rather than replaced by a reflection frame
        exception.StackTrace.Should().Contain(nameof(ThrowingDelegateBubblesTheClrException));
    }

    [Test]
    public void ThrowingDelegateIsCatchableWhenClrExceptionsAreCaught()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("boom", new Func<int>(() => throw new InvalidOperationException("host failure")));

        engine.Evaluate("var m; try { boom(); } catch (e) { m = e.message; } m")
            .AsString().Should().Be("A host operation failed.");
    }

    [Test]
    public void ThrowingDelegateKeepsTheJavaScriptStackTrace()
    {
        var engine = new Engine();
        engine.SetValue("boom", new Action(() => throw new InvalidOperationException("host failure")));

        // a JavaScript error raised from inside the host call keeps the interpreted frames around it
        engine.SetValue("raise", new Action<Engine>(e => e.Execute("throw new Error('inner');")));
        engine.SetValue("self", engine);

        Invoking(() => engine.Execute("function outer() { boom(); } outer();"))
            .Should().Throw<InvalidOperationException>();

        var jsException = Invoking(() => engine.Execute("function outer() { raise(self); } outer();"))
            .Should().Throw<JavaScriptException>().Which;

        jsException.Message.Should().Be("inner");
    }

    [Test]
    public void AwaitableResultsBecomePromises()
    {
        var engine = new Engine();
        engine.SetValue("later", new Func<int, Task<int>>(x => Task.FromResult(x + 1)));

        var promise = engine.Evaluate("later(41)");
        promise.UnwrapIfPromise().AsNumber().Should().Be(42);
    }

    [Test]
    public void TheSameDelegateInstanceWorksOnTwoEngines()
    {
        var shared = new Func<int, int>(x => x * 3);

        var first = new Engine();
        var second = new Engine();
        first.SetValue("f", shared);
        second.SetValue("f", shared);

        first.Evaluate("f(2)").AsNumber().Should().Be(6);
        second.Evaluate("f(3)").AsNumber().Should().Be(9);
        first.Evaluate("f(4)").AsNumber().Should().Be(12);
    }

    [Test]
    public void CapturedStateIsPerDelegateNotPerTargetMethod()
    {
        // Both lambdas compile to the same MethodInfo, which is the metadata cache key - registering
        // them on different engines must not let one wrapper observe the other's captured state.
        static Func<int, int> Adder(int offset) => x => x + offset;

        var first = new Engine();
        var second = new Engine();
        first.SetValue("f", Adder(1));
        second.SetValue("f", Adder(100));

        first.Evaluate("f(10)").AsNumber().Should().Be(11);
        second.Evaluate("f(10)").AsNumber().Should().Be(110);
    }

    [Test]
    public void DirectInvokeAgreesWithTheInterpretedCallSite()
    {
        // Engine.Invoke always takes the array-based entry point while a repeated interpreted call site
        // can take the arity-specialized one; the two must produce the same value for every shape.
        var engine = new Engine();
        engine.SetValue("zero", new Func<string>(() => "z"));
        engine.SetValue("one", new Func<int, string>(a => $"{a}"));
        engine.SetValue("two", new Func<int, string, string>((a, b) => $"{a}{b}"));

        engine.Execute("""
            function callZero() { return zero(); }
            function callOne() { return one(5); }
            function callTwo() { return two(5, 'x'); }
            for (var i = 0; i < 5; i++) { callZero(); callOne(); callTwo(); }
            """);

        engine.Evaluate("callZero()").Should().Be(engine.Invoke("zero"));
        engine.Evaluate("callOne()").Should().Be(engine.Invoke("one", 5));
        engine.Evaluate("callTwo()").Should().Be(engine.Invoke("two", 5, "x"));
    }

    // The tests below warm one call site before asserting, so the arity-specialized lane — only selected
    // once a site has dispatched at least once — is the one under test. Each has an unwarmed twin above;
    // together they pin that the specialized lane answers identically.

    [Test]
    public void AWarmedSiteConvertsAndReturnsExactlyAsAColdOne()
    {
        var engine = new Engine();
        engine.SetValue("one", new Func<int, string>(a => $"{a}"));
        engine.SetValue("two", new Func<int, string, string>((a, b) => $"{a}|{b}"));
        engine.SetValue("nullable", new Func<int?, string>(a => a?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"));

        engine.Execute("""
            function callOne(v) { return one(v); }
            function callTwo(a, b) { return two(a, b); }
            function callNullable(v) { return nullable(v); }
            for (var i = 0; i < 5; i++) { callOne(1); callTwo(1, 'a'); callNullable(1); }
            """);

        engine.Evaluate("callOne(7)").AsString().Should().Be("7");
        engine.Evaluate("callTwo(7, 'z')").AsString().Should().Be("7|z");
        engine.Evaluate("callNullable(7)").AsString().Should().Be("7");
        engine.Evaluate("callNullable(null)").AsString().Should().Be("none");
    }

    [Test]
    public void AWarmedVarianceRelaxedSiteConvertsToTheDelegatesOwnParameterTypes()
    {
        // The unwarmed twin is AVarianceRelaxedDelegateConvertsToItsOwnParameterTypes.
        var recorder = new Recorder();
        var engine = new Engine();
        engine.SetValue("f", new Action<string>(recorder.Record));
        engine.Execute("function call(v) { f(v); } for (var i = 0; i < 5; i++) { call('warm'); }");

        engine.Execute("call(1);");
        recorder.Values.Should().HaveCount(6).And.HaveElementAt(5, "1");
    }

    [Test]
    public void AWarmedSiteKeepsTheHostExceptionAndItsThrowSite()
    {
        var engine = new Engine();
        engine.SetValue("boom", new Func<int, int>(x => x < 0 ? throw new InvalidOperationException("host failure") : x));
        engine.Execute("function call(v) { return boom(v); } for (var i = 0; i < 5; i++) { call(1); }");

        var exception = Invoking(() => engine.Execute("call(-1);"))
            .Should().Throw<InvalidOperationException>()
            .WithMessage("host failure")
            .Which;

        exception.StackTrace.Should().Contain(nameof(AWarmedSiteKeepsTheHostExceptionAndItsThrowSite));
    }

    [Test]
    public void AWarmedSiteStillConvertsAnAwaitableResult()
    {
        var engine = new Engine();
        engine.SetValue("later", new Func<int, Task<int>>(x => Task.FromResult(x + 1)));
        engine.Execute("function call(v) { return later(v); } for (var i = 0; i < 5; i++) { call(1); }");

        engine.Evaluate("call(41)").UnwrapIfPromise().AsNumber().Should().Be(42);
    }
}

internal static class HostDelegateTestExtensions
{
    public static string Shout(this string text) => text + "!";

    public static string Plus(this string text, string other) => text + other;

    public static string PlusAll(this string text, params object[] others) => text + string.Concat(others);
}
