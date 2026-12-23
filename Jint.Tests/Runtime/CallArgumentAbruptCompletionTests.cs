#nullable enable

namespace Jint.Tests.Runtime;

public class CallArgumentAbruptCompletionTests
{
    [Fact]
    public void NestedNativeCallPropagatesUriErrorToCatch()
    {
        var result = new Engine().Evaluate(
            """
            try {
                JSON.parse(decodeURIComponent("74px 0px -25%"));
                "unexpected";
            } catch (error) {
                error.name;
            }
            """);

        result.AsString().Should().Be("URIError");
    }

    [Theory]
    [InlineData("decodeURIComponent(value)", "\"%\"", "URIError")]
    [InlineData("String.fromCodePoint(value)", "-1", "RangeError")]
    public void GenericArgumentEvaluationStopsBeforeCallingTheNativeFunction(
        string expression,
        string input,
        string expectedError)
    {
        var result = new Engine().Evaluate(
            $$"""
            const values = [];
            let laterArguments = 0;
            function invoke(value) {
                try {
                    values.push({{expression}}, laterArguments++, "last");
                    return "unexpected";
                } catch (error) {
                    return error.name;
                }
            }
            const error = invoke({{input}});
            error + "|" + laterArguments + "|" + values.length;
            """);

        result.AsString().Should().Be(expectedError + "|0|0");
    }

    [Fact]
    public void WarmFastCallDoesNotInvokeTheNativeFunctionAfterAnArgumentThrows()
    {
        var result = new Engine().Evaluate(
            """
            const values = [];
            function append(value) {
                return values.push(decodeURIComponent(value));
            }
            append("first");
            append("second");
            let caught = "";
            try {
                append("%");
            } catch (error) {
                caught = error.name;
            }
            caught + "|" + values.join(",");
            """);

        result.AsString().Should().Be("URIError|first,second");
    }

    [Fact]
    public void WarmRegisterCallDoesNotInvokeTheScriptFunctionAfterAnArgumentThrows()
    {
        var result = new Engine().Evaluate(
            """
            let calls = 0;
            function target(value) {
                calls++;
            }
            function invoke(value) {
                return target(decodeURIComponent(value));
            }
            invoke("first");
            invoke("second");
            let caught = "";
            try {
                invoke("%");
            } catch (error) {
                caught = error.name;
            }
            caught + "|" + calls;
            """);

        result.AsString().Should().Be("URIError|2");
    }

    [Fact]
    public void SpreadArgumentEvaluationStopsBeforeCallingTheNativeFunction()
    {
        var result = new Engine().Evaluate(
            """
            const values = [];
            let laterArguments = 0;
            function invoke(value) {
                try {
                    values.push(...[decodeURIComponent(value), laterArguments++]);
                    return "unexpected";
                } catch (error) {
                    return error.name;
                }
            }
            const error = invoke("%");
            error + "|" + laterArguments + "|" + values.length;
            """);

        result.AsString().Should().Be("URIError|0|0");
    }

    /// <summary>
    /// A tagged template is an EvaluateCall: the tag is read, the substitutions are evaluated, and only then is a tag
    /// that is not callable a TypeError (https://tc39.es/ecma262/#sec-evaluatecall, sebastienros/jint#4985).
    /// </summary>
    [Fact]
    public void ATagThatIsNotCallableThrowsAfterTheSubstitutions()
    {
        new Engine().Evaluate("""
            var tag;
            var log = [];
            try {
              tag`${log.push("substitution")}`;
            } catch (e) {
              log.push(e.name);
            }
            try {
              tag`${(() => { throw new RangeError("from the substitution"); })()}`;
            } catch (e) {
              log.push(e.name);
            }
            log.join();
            """).AsString().Should().Be("substitution,TypeError,RangeError");
    }

    [Theory]
    [InlineData("(1)`x`", "TypeError")]
    [InlineData("(1)`${s('a')}${s('b')}`", "a,b,TypeError")]
    [InlineData("({ get m() { s('get'); return 1; } }).m`${s('a')}`", "get,a,TypeError")]
    [InlineData("({})[{ toString() { s('key'); return 'm'; } }]`${s('a')}`", "key,a,TypeError")]
    [InlineData("with ({ t: 1 }) { t`${s('a')}` }", "a,TypeError")]
    [InlineData("(function () { return (void 0)`${s('a')}`; })()", "a,TypeError")]
    [InlineData("(function () { 'use strict'; return (void 0)`${s('a')}`; })()", "a,TypeError")]
    // The value the tag had before the substitutions is the one that is called.
    [InlineData("var late; late`${late = () => s('called')}`", "TypeError")]
    // What the tag itself throws still comes first.
    [InlineData("missing`${s('a')}`", "ReferenceError")]
    [InlineData("null.m`${s('a')}`", "TypeError")]
    [InlineData("({ get m() { throw new RangeError(); } }).m`${s('a')}`", "RangeError")]
    // A callable tag.
    [InlineData("((strings, a) => s(strings.length + a))`${s('a')}`", "a,2a")]
    public void TheTagIsReadBeforeTheSubstitutionsAndCheckedAfterThem(string source, string expected)
    {
        new Engine().Evaluate($$"""
            var log = [];
            function s(value) { log.push(value); return value; }
            try { {{source}} } catch (e) { log.push(e.name); }
            log.join();
            """).AsString().Should().Be(expected);
    }

    [Fact]
    public void TheErrorOfATagThatIsNotCallableKeepsItsMessageAndPlace()
    {
        var engine = new Engine();

        var ex = Invoking(() => engine.Execute("var tag, a = 1;\n  tag`x${\na}`;")).Should().ThrowExactly<Jint.Runtime.JavaScriptException>().Which;

        ex.Message.Should().Be("Argument must be callable");
        ex.Location.Start.Line.Should().Be(2);
        ex.Location.Start.Column.Should().Be(2);
    }
}
