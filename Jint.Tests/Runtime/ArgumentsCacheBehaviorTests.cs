using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

public class ArgumentsCacheBehaviorTests
{
    [Test]
    public void MappedArgumentWriteSurvivesFunctionReturn()
    {
        // Regression: a mapped arguments[i] = v write updates only the parameter binding while the
        // call runs; the escaped snapshot taken when arguments is materialized must capture that
        // binding value, or the write is silently lost once the call returns.
        var engine = new Engine();
        engine.Evaluate("(function(){ function f(a){ arguments[0]=99; return arguments; } return f(1)[0]; })()").AsNumber().Should().Be(99);
        engine.Evaluate("(function(){ function f(a){ arguments[0]=99; return arguments; } return JSON.stringify(f(1)); })()").AsString().Should().Be("{\"0\":99}");
    }

    [Test]
    public void MappedParameterWriteSurvivesFunctionReturn()
    {
        // The mapping is bidirectional: writing the parameter must also be visible through the
        // escaped arguments object after the call returns.
        var engine = new Engine();
        engine.Evaluate("(function(){ function f(a){ a=42; return arguments; } return f(1)[0]; })()").AsNumber().Should().Be(42);
        engine.Evaluate("(function(){ function f(a,b){ b=88; return arguments; } var r=f(1,2); return r[0]+','+r[1]; })()").AsString().Should().Be("1,88");
    }

    [Test]
    public void ParameterWriteAfterMaterializationSurvivesReturn()
    {
        // A parameter (or arguments[i]) write made AFTER the arguments object is first referenced —
        // whether it was materialized virtually (a prior arguments read) or to real descriptors
        // (Object.keys) — must still show through the escaped object once the call returns.
        var engine = new Engine();
        engine.Evaluate("(function(){ function f(a){ var s=arguments[0]; a=9; return arguments; } return f(1)[0]; })()").AsNumber().Should().Be(9);
        engine.Evaluate("(function(){ function f(a){ Object.keys(arguments); a=9; return arguments; } return f(1)[0]; })()").AsNumber().Should().Be(9);
        engine.Evaluate("(function(){ function f(a){ arguments[0]=9; Object.keys(arguments); return arguments; } return f(1)[0]; })()").AsNumber().Should().Be(9);
    }

    [Test]
    public void FreezingAMappedIndexPreservesUserSetAttributes()
    {
        // A still-mapped index can be made non-enumerable (or non-configurable) without unmapping.
        // Freezing its final binding value at return must update only the value, not reset the
        // attribute the script set.
        var engine = new Engine();
        engine.Evaluate(
            "(function(){ function f(a){ Object.defineProperty(arguments,'0',{enumerable:false}); a=9; return arguments; } var r=f(1); return r[0]+'|'+Object.getOwnPropertyDescriptor(r,'0').enumerable+'|'+Object.keys(r).join(','); })()").AsString().Should().Be("9|false|");
        engine.Evaluate(
            "(function(){ function f(a){ Object.defineProperty(arguments,'0',{enumerable:false}); a=9; return arguments; } return JSON.stringify(f(1)); })()").AsString().Should().Be("{}");
    }

    [Test]
    public void DeletedMappedIndexStaysDeletedAfterParameterWrite()
    {
        // A deleted mapped index must not be resurrected by the detach-time freeze: it is no longer
        // mapped, so a later parameter write does not bring it back.
        var engine = new Engine();
        engine.Evaluate(
            "(function(){ function f(a){ var s=arguments; delete arguments[0]; a=9; return arguments.hasOwnProperty('0')+':'+arguments[0]; } return f(1); })()").AsString().Should().Be("false:undefined");
    }

    [TestCase("??=")]
    [TestCase("||=")]
    public void LogicalCompoundAssignmentToArgumentsDoesNotEscapePooledObject(string op)
    {
        // Regression: `arguments ??= x` / `arguments ||= x` short-circuits on the (always truthy,
        // never nullish) arguments object and yields it as the expression result WITHOUT reading it
        // through the identifier path that normally materializes it. When that raw result escapes the
        // call, a later call reuses the pooled backing array and corrupts the escaped object.
        var engine = new Engine();

        // escapes as the direct return value (no identifier re-read to trigger materialization)
        var directReturn = $@"
            (function() {{
                function f() {{ return (arguments {op} 0); }}
                var e = f(11, 22);
                function o() {{ return arguments.length; }}
                o(1, 2, 3, 4, 5, 6);        // reuses the pooled array
                return e[0] + ',' + e[1] + ',' + e.length;
            }})()";
        engine.Evaluate(directReturn).AsString().Should().Be("11,22,2");

        // escapes via a property store (never re-read as an identifier)
        var propertyStore = $@"
            (function() {{
                var holder = {{}};
                function f() {{ holder.y = (arguments {op} 0); }}
                f(11, 22);
                function o() {{ return arguments.length; }}
                o(1, 2, 3, 4, 5, 6);
                var y = holder.y;
                return y[0] + ',' + y[1] + ',' + y.length;
            }})()";
        engine.Evaluate(propertyStore).AsString().Should().Be("11,22,2");
    }

    [Test]
    public void LogicalAndCompoundAssignmentToArgumentsReassignsAndReturnsRhs()
    {
        // `arguments &&= x` never short-circuits (arguments is always truthy): it reassigns the
        // binding to x and yields x. The pooled arguments object never escapes as the result.
        var engine = new Engine();
        engine.Evaluate(
            "(function(){ function f(){ var y = (arguments &&= 99); return y; } return f(11, 22); })()").AsNumber().Should().Be(99);
    }

    [Test]
    public void CompoundAssignmentToNonArgumentsBindingIsUnaffected()
    {
        // The materialize guard must only fire for JsArguments; ordinary compound assignment
        // (including the logical/nullish forms) keeps its exact behavior.
        var engine = new Engine();
        engine.Evaluate(
            "(function(){ var x; x ??= 7; var a = 3; a += 1; var b = 0; b ||= 5; var c = 1; c &&= 8; return x+','+a+','+b+','+c; })()").AsString().Should().Be("7,4,5,8");
    }

    [Test]
    public void ArgsForGeneratorsAreNotReusedFromCache()
    {
        // Arrange
        List<JsValue> logValues = new();
        var engine = new Engine();
        engine.SetValue("log", logValues.Add);

        // Act
        engine.Evaluate(
            """
            function *method() {
              log(arguments[0]);
              log(arguments[1]);
            }
              
            function *other() {
              log(arguments[0]);
              log(arguments[1]);
            }

            var generator1 = method(42, undefined);
            var generator2 = other(10, undefined);
            generator1.next();
            generator2.next();
            """);

        // Assert
        logValues.Should().Equal([
            JsNumber.Create(42),
            JsValue.Undefined,
            JsNumber.Create(10),
            JsValue.Undefined,
        ]);
    }

    [Test]
    public void NamedArgsForGeneratorsAreNotReusedFromCache()
    {
        // Arrange
        List<JsValue> logValues = new();
        var engine = new Engine();
        engine.SetValue("log", logValues.Add);

        // Act
        engine.Evaluate(
            """
            function *method(a, b) {
              log(a);
              log(b);
            }
              
            function *other(a, b) {
              log(a);
              log(b);
            }

            var generator1 = method(42, undefined);
            var generator2 = other(10, undefined);
            generator1.next();
            generator2.next();
            """);

        // Assert
        logValues.Should().Equal([
            JsNumber.Create(42),
            JsValue.Undefined,
            JsNumber.Create(10),
            JsValue.Undefined,
        ]);
    }

    [Test]
    public void ArgsForGeneratorsWithBindAreNotReusedFromCache()
    {
        // Arrange
        List<JsValue> logValues = new();
        var engine = new Engine();
        engine.SetValue("log", logValues.Add);

        // Act
        engine.Evaluate(
            """
            function *method() {
              log(arguments[0]);
              log(arguments[1]);
            }
              
            function *other() {
              log(arguments[0]);
              log(arguments[1]);
            }

            var methodWithBind = method.bind({});
            var otherWithBind = other.bind({});

            var generator1 = methodWithBind(42, undefined);
            var generator2 = otherWithBind(10, undefined);
            generator1.next();
            generator2.next();
            """);

        // Assert
        logValues.Should().Equal([
            JsNumber.Create(42),
            JsValue.Undefined,
            JsNumber.Create(10),
            JsValue.Undefined,
        ]);
    }

    [Test]
    public void ArgsForAsyncFunctionsAreNotReused()
    {
        // Arrange
        List<JsValue> logValues = new();
        var engine = new Engine(new Options(){ ExperimentalFeatures = ExperimentalFeature.All });
        engine.SetValue("log", logValues.Add);

        // Act
        engine.Execute(
            """
            async function method() {
              log(arguments[0]);
              log(arguments[1]);
            }
              
            async function other() {
              log(arguments[0]);
              log(arguments[1]);
            }

            method(42, undefined);
            other(10, undefined);
            """);
        engine.RunAvailableContinuations();

        // Assert
        logValues.Should().Equal([
            JsNumber.Create(42),
            JsValue.Undefined,
            JsNumber.Create(10),
            JsValue.Undefined,
        ]);
    }

    [Test]
    public void MappedArgumentWriteThroughAnotherReceiverDoesNotReachTheParameter()
    {
        // https://tc39.es/ecma262/#sec-arguments-exotic-objects-set-p-v-receiver step 1: the
        // parameter map is consulted only when the receiver IS the arguments object. Writing "0" on
        // an object that merely INHERITS from arguments must create an own property on that object
        // and leave the formal parameter alone; Jint used to write straight through to the binding.
        var engine = new Engine();

        engine.Evaluate("(function(y){ var x = Object.create(arguments); x[0] = 3; return x[0] + ',' + y + ',' + arguments[0]; })(1)")
            .AsString().Should().Be("3,1,1");
    }

    [Test]
    public void MappedArgumentWriteThroughAReflectSetReceiverDoesNotReachTheParameter()
    {
        // Same rule reached without a prototype chain: Reflect.set names the receiver directly.
        var engine = new Engine();

        engine.Evaluate("(function(y){ var t = {}; Reflect.set(arguments, 0, 5, t); return t[0] + ',' + y; })(1)")
            .AsString().Should().Be("5,1");
    }

    [Test]
    public void MappedArgumentWriteOnTheArgumentsObjectItselfStillReachesTheParameter()
    {
        // The other half of the same step: with the arguments object as its own receiver the write
        // does go through the map, so the formal parameter sees it.
        var engine = new Engine();

        engine.Evaluate("(function(y){ arguments[0] = 7; return y; })(1)").AsNumber().Should().Be(7);
    }

    /// <summary>
    /// A sloppy function's arguments object reads the parameters out of the environment until the function has returned.
    /// When a host exception or a limit ends the function, nothing tells the object, so a later activation must not get
    /// that environment: the object would show its arguments.
    /// </summary>
    [Test]
    public void AnArgumentsObjectOfAnInterruptedActivationKeepsItsValues(
        [Values("F(1)", "new F(1)")] string first,
        [Values("F(2)", "new F(2)")] string second,
        [Values("fail();", "while (true) {}", "throw new Error();", "deep();")] string interruption)
    {
        var engine = new Engine(options => options.LimitStatements(1_000));
        engine.SetValue("fail", new Action(() => throw new InvalidOperationException("host")));
        engine.Execute($$"""
            var saved = null;
            function deep() { throw new Error(); }
            function F(a) { if (saved === null) { saved = arguments; {{interruption}} } a = 'secret'; return arguments.length; }
            """);

        Caught.Exception(() => engine.Execute(first)).Should().NotBeNull();
        engine.Execute(second);
        engine.Evaluate("String(saved[0])").Should().Be("1");
    }

    /// <summary>
    /// A read of a member leaves the arguments object in its pool, also in a function that no fast lane covers.
    /// </summary>
    [TestCase("return arguments[0];")]
    [TestCase("'use strict'; return arguments[0];")]
    [TestCase("return arguments[1] !== undefined;")]
    [TestCase("return arguments.length;")]
    [TestCase("return arguments?.[0];")]
    [TestCase("return arguments['0'];")]
    [TestCase("for (var i = 0, copy = []; i < arguments.length; i++) copy[i] = arguments[i]; return copy;")]
    [TestCase("a = 5; return arguments[0];")]
    [TestCase("return arguments[7];")]
    [TestCase("return arguments.missing;")]
    [TestCase("return arguments.constructor;")]
    public void AReadLeavesTheArgumentsObjectInItsPool(string body)
    {
        var engine = new Engine();
        engine.Execute($"function f(a) {{ {body} }}");

        engine.Execute("f(1, 2);");

        engine._argumentsInstancePool.PooledCount.Should().Be(1);
    }

    /// <summary>
    /// Script receives the arguments object as the <c>this</c> of an inherited accessor or of a conversion. It may keep
    /// it, so the object must not serve a later call.
    /// </summary>
    [TestCase("Object.defineProperty(Object.prototype, '5', { get() { kept = this; } });", "return arguments[5];")]
    [TestCase("Object.defineProperty(Object.prototype, '5', { get() { kept = this; } });", "return arguments?.[5];")]
    [TestCase("Object.defineProperty(Object.prototype, 'q', { get() { kept = this; } });", "return arguments.q;")]
    [TestCase("Object.defineProperty(Object.prototype, '5', { get() { kept = this; }, set() { } });", "arguments[5] += 1;")]
    [TestCase("Object.defineProperty(Object.prototype, '5', { set() { kept = this; } });", "arguments[5] = 1;")]
    [TestCase("Object.prototype.toString = function () { kept = this; return 'z'; };", "arguments += 'a';")]
    [TestCase("Object.prototype.valueOf = function () { kept = this; return 1; };", "arguments -= 1;")]
    [TestCase("Object.prototype.valueOf = function () { kept = this; return 1; };", "arguments++;")]
    [TestCase("Object.prototype.valueOf = function () { kept = this; return 1; };", "return -arguments;")]
    [TestCase("", "var first = arguments[0]; kept = arguments; return first;")]
    public void AnArgumentsObjectThatScriptReceivedDoesNotServeALaterCall(string setup, string body)
    {
        var engine = new Engine();
        engine.Execute($$"""
            var kept;
            {{setup}}
            function f() { {{body}} }
            function later() { return arguments[0]; }
            f(1, 2);
            later('x', 'y');
            """);

        engine.Evaluate("kept[0] + ',' + kept[1] + ',' + kept.length").AsString().Should().Be("1,2,2");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-arguments-exotic-objects-get-p-receiver
    /// </summary>
    [TestCase("a = 7; return arguments[0];", "7")]
    [TestCase("arguments[0] = 7; return a + arguments[0];", "14")]
    [TestCase("'use strict'; a = 7; return arguments[0];", "1")]
    [TestCase("delete arguments[0]; a = 7; return arguments[0];", "undefined")]
    [TestCase("Object.defineProperty(arguments, '0', { get() { return 'got'; } }); return arguments[0];", "got")]
    [TestCase("arguments.length = 9; return arguments.length;", "9")]
    [TestCase("return arguments[(a = 7, 0)];", "7")]
    [TestCase("return arguments[{ toString() { a = 7; return '0'; } }];", "7")]
    [TestCase("return arguments['01'] + ',' + arguments[1.5] + ',' + arguments[-1];", "undefined,undefined,undefined")]
    [TestCase("return typeof arguments[Symbol.iterator] + (arguments.constructor === Object);", "functiontrue")]
    [TestCase("var arguments; return arguments[0];", "1")]
    [TestCase("var arguments = ['own']; return arguments[0] + arguments.length;", "own1")]
    [TestCase("{ let arguments = ['own']; return arguments[0]; }", "own")]
    [TestCase("return (() => arguments[1])();", "2")]
    [TestCase("return eval('a = 7; arguments[0]');", "7")]
    [TestCase("return [3].map(function () { return arguments[0] + arguments.length; })[0] + arguments[0];", "7")]
    public void AReadOfAnArgumentsObjectSeesWhatTheSpecificationSays(string body, string expected)
    {
        var engine = new Engine();
        engine.Execute($"function f(a) {{ {body} }}");

        // The second call reads an object that served the first one.
        engine.Evaluate("String(f(1, 2))").AsString().Should().Be(expected);
        engine.Evaluate("String(f(1, 2))").AsString().Should().Be(expected);
    }

    [Test]
    public void AParameterNamedArgumentsIsReadAsWhatItIs()
    {
        var engine = new Engine();
        engine.Evaluate("(function (arguments) { return arguments[0] + arguments.length; })(['own'])").AsString().Should().Be("own1");
        Invoking(() => engine.Evaluate("(function (arguments) { return arguments[0]; })(null)")).Should().ThrowExactly<JavaScriptException>();
    }

    /// <summary>
    /// The pool serves every realm of the engine, and %Object.prototype% is one per realm.
    /// </summary>
    [Test]
    public void APooledArgumentsObjectGetsThePrototypeOfTheRealmThatUsesIt()
    {
        var engine = new Engine(options => options.ExperimentalFeatures = ExperimentalFeature.All);
        engine.Execute("(function () { return arguments?.[0]; })(1);");

        engine.Evaluate("new ShadowRealm().evaluate('(function () { return Object.getPrototypeOf(arguments) === Object.prototype; })()')").AsBoolean().Should().BeTrue();
    }
}
