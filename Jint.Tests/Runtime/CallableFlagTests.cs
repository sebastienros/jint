using System.Reflection;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

public class CallableFlagTests
{
    /// <summary>
    /// Call sites decide callability from <c>InternalTypes.Callable</c> rather than an
    /// <c>is ICallable</c> interface check, so every <see cref="JsValue"/> that implements
    /// <c>ICallable</c> must set the flag in its constructor chain. Rather than enumerate every
    /// concrete function class (there are dozens, and the list would churn), this pins the actual
    /// invariant: each one derives from a root that sets the flag. A new <c>ICallable</c> value type
    /// that skips the flag fails here instead of silently throwing "x is not a function" at runtime.
    /// </summary>
    [Test]
    public void EveryCallableJsValueDerivesFromAFlagSettingRoot()
    {
        var flagSettingRoots = new[]
        {
            typeof(Function),
            typeof(NamespaceReference),
            // internal: the callable JsProxy and IsHTMLDDA are resolved by name below
        };

        var assembly = typeof(Engine).Assembly;
        var callableInterface = assembly.GetType("Jint.Native.ICallable", throwOnError: true)!;
        var roots = flagSettingRoots
            .Concat(new[] { assembly.GetType("Jint.Native.JsProxy+Callable", throwOnError: true)!, assembly.GetType("Jint.Native.IsHTMLDDA", throwOnError: true)! })
            .ToArray();

        var unflagged = assembly.GetTypes()
            .Where(t => !t.IsAbstract
                        && !t.IsInterface
                        && typeof(JsValue).IsAssignableFrom(t)
                        && callableInterface.IsAssignableFrom(t)
                        && !Array.Exists(roots, r => r.IsAssignableFrom(t)))
            .Select(t => t.FullName)
            .ToArray();

        unflagged.Should().BeEmpty(
            "every ICallable JsValue must set InternalTypes.Callable in its constructor (add it, then add the type here as a root if it is a new root)");
    }

    /// <summary>
    /// The call path also decides whether a callee gets a call-stack frame from
    /// <c>InternalTypes.Function</c> rather than <c>is Function</c>, so the flag must agree with the type
    /// exactly: every <see cref="Function"/> carries it and every other <c>ICallable</c> root does not —
    /// if one of those did, it would be reinterpreted as a <see cref="Function"/> and pushed onto the call
    /// stack. <c>ObjectInstance.UnwrapFromGetter</c> reads the flag the same way and reinterprets with
    /// <c>Unsafe.As</c>, where a disagreement is memory corruption rather than a wrong stack trace.
    /// </summary>
    [Test]
    public void OnlyFunctionCarriesTheFunctionFlag()
    {
        var engine = new Engine(options => options.AllowClr(typeof(System.Collections.Generic.List<>).Assembly));

        // a Function: ordinary script function, a built-in, a bound function (which is one too), a getter,
        // a class method, an arrow, a generator and a CLR-backed function
        AssertFunctionFlag(engine.Evaluate("(function () {})"), expected: true);
        AssertFunctionFlag(engine.Evaluate("String.prototype.charAt"), expected: true);
        AssertFunctionFlag(engine.Evaluate("(function () {}).bind(null)"), expected: true);   // BindFunction
        AssertFunctionFlag(engine.Evaluate("Object.getOwnPropertyDescriptor(Map.prototype, 'size').get"), expected: true);
        AssertFunctionFlag(engine.Evaluate("(class { m() {} }).prototype.m"), expected: true);
        AssertFunctionFlag(engine.Evaluate("(() => {})"), expected: true);
        AssertFunctionFlag(engine.Evaluate("(function* () {})"), expected: true);
        AssertFunctionFlag(engine.Evaluate("System.String.Format"), expected: true);

        // ICallable but NOT Function — these must not be reinterpreted as functions
        AssertFunctionFlag(engine.Evaluate("new Proxy(function () {}, {})"), expected: false); // JsProxy+Callable
        AssertFunctionFlag(engine.Evaluate("importNamespace('System.Collections.Generic')"), expected: false); // NamespaceReference
        AssertFunctionFlag(new Jint.Native.IsHTMLDDA(engine, engine.Realm), expected: false); // Annex B's [[IsHTMLDDA]] bearer

        // and calling each of them still works, i.e. both branches are exercised
        Assert.That(engine.Evaluate("(function (a, b) { return a + b; }).bind(null, 1)(2)").AsNumber(), Is.EqualTo(3d));
        Assert.That(engine.Evaluate("new Proxy(function (a, b) { return a + b; }, {})(1, 2)").AsNumber(), Is.EqualTo(3d));
    }

    /// <summary>
    /// What the flag buys, seen from the other side: a bound call owns a call-stack frame, between the one of its target
    /// and the one of whoever called the bound function.
    /// </summary>
    [Test]
    public void ABoundCallOwnsACallStackFrame()
    {
        var engine = new Engine();
        engine.Execute(
            """
            function inner() { return new Error('x'); }
            function outer() { return inner.bind(null)(); }
            """,
            "app.js");

        var stack = engine.Evaluate("outer()").AsObject().Get("stack").AsString();
        var frames = stack.Split(['\n'], StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).ToArray();

        frames[0].Should().StartWith("at inner (app.js:1:");
        frames[1].Should().StartWith("at bound inner (app.js:2:");
        frames[2].Should().StartWith("at outer (app.js:2:");
    }

    private static void AssertFunctionFlag(Jint.Native.JsValue value, bool expected)
    {
        var isFunction = value is Function;
        isFunction.Should().Be(expected, "`is Function` for {0}", value.GetType());

        // read the internal flag through the same enum the call path uses
        var type = (global::Jint.Runtime.InternalTypes) typeof(Jint.Native.JsValue)
            .GetField("_type", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(value)!;
        var flagged = (type & global::Jint.Runtime.InternalTypes.Function) != global::Jint.Runtime.InternalTypes.Empty;

        flagged.Should().Be(expected, "InternalTypes.Function for {0} must agree with `is Function`", value.GetType());
    }

    /// <summary>
    /// The flag is only meaningful if it agrees with the interface check for values that actually
    /// reach a call site, so exercise the four shapes that are easy to get wrong: an ordinary
    /// function, a bound function, a proxy over a function, and the interop namespace reference
    /// (which is callable purely to bind generic types).
    /// </summary>
    [Test]
    public void FlaggedCallablesAreCallableFromScript()
    {
        var engine = new Engine(options => options.AllowClr(typeof(System.Collections.Generic.List<>).Assembly));

        Assert.That(engine.Evaluate("(function (a, b) { return a + b; })(1, 2)").AsNumber(), Is.EqualTo(3d));
        Assert.That(engine.Evaluate("(function (a, b) { return a + b; }).bind(null, 1)(2)").AsNumber(), Is.EqualTo(3d));
        Assert.That(engine.Evaluate("new Proxy(function (a, b) { return a + b; }, {})(1, 2)").AsNumber(), Is.EqualTo(3d));

        // NamespaceReference.Call: binds the generic type argument, so the result is constructible.
        Assert.That(engine.Evaluate("""
            var listType = importNamespace('System.Collections.Generic').List(System.String);
            var list = new listType();
            list.Add('x');
            list.Count;
            """).AsNumber(), Is.EqualTo(1d));
    }
}
