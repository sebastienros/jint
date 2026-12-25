namespace Jint.Tests.Runtime;

public class JintFailureTest
{
    [Fact]
    public void ShouldHandleCaseBlockLexicalScopeCorrectly()
    {
        var engine = new Engine();
        engine.SetValue("switchVal", 1);
        engine.SetValue("getCoffee", new Func<string>(() => "coffee"));

        engine.Execute(@"
        function myFunc() {
            switch(switchVal) {
                case 0:
                    const text = getCoffee();
                    return text;
                    break;
                case 1:
                    const line = getCoffee();
                    return line;
                    break;
            }
        }
        ");

        engine.Evaluate("myFunc()").Should().Be("coffee");
    }

    [Fact]
    public void UnlabeledBreakShouldBeConsumedByLabeledSwitch()
    {
        // An unlabeled `break` inside a labeled switch must be absorbed by the switch, letting
        // execution continue after it. Previously the switch only absorbed a break whose target
        // matched its own label, so the unlabeled break escaped and the function fell off its end.
        var engine = new Engine();
        var result = engine.Evaluate(@"
            (function () {
                function f(e) {
                    var o = 0;
                    e: switch (e) {
                        case 1: o = 8; break;
                        default: o = 29;
                    }
                    return o;
                }
                return f(1);
            })();");

        result.Should().Be(8);
    }

    [Fact]
    public void LabeledBreakStillEscapesLabeledSwitch()
    {
        var engine = new Engine();
        var result = engine.Evaluate(@"
            (function () {
                function f(e) {
                    var o = 0;
                    e: switch (e) {
                        case 1: o = 8; break e;
                        default: o = 29;
                    }
                    o = 100;
                    return o;
                }
                return f(1);
            })();");

        result.Should().Be(100);
    }

    [Fact]
    public void UnlabeledBreakInNestedSwitchStaysInnermost()
    {
        var engine = new Engine();
        var result = engine.Evaluate(@"
            (function () {
                function f(x) {
                    var o = 0;
                    outer: switch (x) {
                        default:
                            switch (x) { case 5: o = 1; break; }
                            o = 2;
                    }
                    return o;
                }
                return f(5);
            })();");

        result.Should().Be(2);
    }

    /// <summary>
    /// The bindings of a switch block end with the switch, also when a case test throws.
    /// https://tc39.es/ecma262/#sec-switch-statement-runtime-semantics-evaluation
    /// </summary>
    [Theory]
    [InlineData("let x = 'outer'; try { switch (1) { case bad(): let x = 1; } } catch { return x; }", "outer")]
    [InlineData("let x = 'outer'; try { switch (1) { case 0: const x = 1; case bad(): } } catch { } return x;", "outer")]
    [InlineData("try { try { switch (1) { case bad(): let x = 1; } } finally { return typeof x; } } catch { }", "undefined")]
    [InlineData("let f = () => 'outer'; try { switch (1) { case bad(): function f() { return 'inner'; } } } catch { } return f();", "outer")]
    [InlineData("const o = []; for (let i = 0; i < 2; i++) { try { switch (1) { case i || bad(): let x = i; o.push((() => [x, i])()); } } catch (e) { o.push(e); } } return o.join();", "bad,1,1")]
    public void AThrowingCaseTestLeavesTheSwitchBlock(string body, string expected)
    {
        var engine = new Engine();
        engine.Execute("function bad() { throw 'bad'; }");

        engine.Evaluate($"(function () {{ {body} }})()").Should().Be(expected);
    }
}
