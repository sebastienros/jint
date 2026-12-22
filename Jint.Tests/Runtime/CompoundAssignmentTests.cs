using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// Compound assignment to slot-stored bindings (the discard-mode fast paths) must stay
/// observably identical to the materialized path.
/// </summary>
public class CompoundAssignmentTests
{
    [Fact]
    public void StringAppendLoopInFunction()
    {
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("function f() { var s = ''; for (var i = 0; i < 100; i++) { s += 'ab'; } return s; } f();").AsString();

        result.Should().Be(string.Concat(Enumerable.Repeat("ab", 100)));
    }

    [Fact]
    public void RightSideReassignmentIsOverwrittenByTheCompoundResult()
    {
        // A compound assignment reads the left value before the right-hand side runs and stores the result
        // after it, so a reassignment inside the right-hand side is overwritten — "xa", as V8 answers. Both
        // lanes used to answer "z": the string lane appended into the value it had read and skipped the store,
        // leaving the reassignment standing (#4259).
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("function f() { var s = ''; s += 'x'; s += (s = 'z', 'a'); return s; } f();").AsString();

        result.Should().Be("xa");
    }

    [Fact]
    public void RightSideReassignmentOnNumberSlot()
    {
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("function f() { var n = 5; n += (n = 1, 2); return n; } f();").AsNumber();

        result.Should().Be(7);
    }

    [Fact]
    public void CompoundAssignToConstThrowsTypeError()
    {
        var engine = new Engine(static options => options.Strict());

        var ex = Invoking(() => engine.Execute("function f() { const c = 'a'; c += 'b'; } f();")).Should().ThrowExactly<JavaScriptException>().Which;
        ex.Error.InstanceofOperator(engine.Intrinsics.TypeError).Should().BeTrue();
    }

    [Fact]
    public void CompoundAssignInTemporalDeadZoneThrowsReferenceError()
    {
        var engine = new Engine(static options => options.Strict());

        var ex = Invoking(() => engine.Execute("function f() { { t += 'x'; let t; } } f();")).Should().ThrowExactly<JavaScriptException>().Which;
        ex.Error.InstanceofOperator(engine.Intrinsics.ReferenceError).Should().BeTrue();
    }

    [Fact]
    public void NumberSlotWithStringRightHandSide()
    {
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("function f() { var n = 2; n += 'x'; return n; } f();").AsString();

        result.Should().Be("2x");
    }

    [Fact]
    public void RightSideReassignmentOfAGlobalIsOverwritten()
    {
        // a global binding is no slot, so this is the materialized lane's own store
        var engine = new Engine();

        engine.Evaluate("var s = ''; s += 'x'; s += (s = 'z', 'a'); s;").AsString().Should().Be("xa");
    }

    [Fact]
    public void RightSideReassignmentIsOverwrittenInEvalBody()
    {
        // eval bodies have completion-value semantics, so their expression statements take the
        // value-producing lane; it must store the compound result exactly as the discard lane does.
        var engine = new Engine(static options => options.Strict());
        var result = engine.Evaluate("eval(\"var s = ''; s += 'x'; s += (s = 'z', 'a'); s;\")").AsString();

        result.Should().Be("xa");
    }

    [Fact]
    public void CompoundAssignmentIsTheEvalCompletionValue()
    {
        var engine = new Engine(static options => options.Strict());

        engine.Evaluate("eval(\"var s = 'a'; s += 'b';\")").AsString().Should().Be("ab");
        engine.Evaluate("eval(\"var q = 'a'; var t = (q += 'b'); t + '|' + q;\")").AsString().Should().Be("ab|ab");
    }

    [Fact]
    public void ConstCompoundAssignInEvalThrowsTypeError()
    {
        var engine = new Engine(static options => options.Strict());

        var ex = Invoking(() => engine.Execute("eval(\"const c = 'a'; c += 'b';\");")).Should().ThrowExactly<JavaScriptException>().Which;
        ex.Error.InstanceofOperator(engine.Intrinsics.TypeError).Should().BeTrue();
    }

    [Fact]
    public void StringAppendLoopInsideEval()
    {
        var engine = new Engine(static options => options.Strict());
        engine.Execute("var out; var src = \"var s = ''; for (var i = 0; i < 50; i++) { s += 'q'; } out = s;\";");

        for (var i = 0; i < 3; i++)
        {
            engine.Execute("eval(src);");
            engine.Evaluate("out").AsString().Should().Be(new string('q', 50));
        }
    }
}
