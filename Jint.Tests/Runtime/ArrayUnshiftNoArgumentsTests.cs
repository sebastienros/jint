#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Array.prototype.unshift moves the existing elements and writes the new ones only "If argCount &gt; 0"
/// (https://tc39.es/ecma262/#sec-array.prototype.unshift); with no arguments it reads length and sets length.
/// Expected values are Node's.
/// </summary>
public class ArrayUnshiftNoArgumentsTests
{
    private const string Setup = """
        var log = [];
        function trace(target) {
          return new Proxy(target, {
            has(t, k) { log.push("has " + String(k)); return Reflect.has(t, k); },
            get(t, k, r) { log.push("get " + String(k)); return Reflect.get(t, k, r); },
            set(t, k, v, r) { log.push("set " + String(k)); return Reflect.set(t, k, v, r); },
            deleteProperty(t, k) { log.push("delete " + String(k)); return Reflect.deleteProperty(t, k); }
          });
        }
        """;

    [Fact]
    public void NoArgumentsOnlyReadsAndSetsLength()
    {
        var engine = new Engine();
        engine.Execute(Setup);

        engine.Evaluate("var p = trace([1, 2]); Array.prototype.unshift.call(p) + ' | ' + log.join(', ')").AsString()
            .Should().Be("2 | get length, set length");
    }

    [Fact]
    public void NoArgumentsOnAnArrayLikeLeavesTheElementsAlone()
    {
        var engine = new Engine();
        engine.Execute(Setup);

        engine.Evaluate("""
            var o = trace({ length: 3, 0: "a", 2: "c" });
            var r = Array.prototype.unshift.call(o);
            var trail = log.join(", ");
            r + " " + JSON.stringify(o) + " | " + trail;
            """).AsString().Should().Be("""3 {"0":"a","2":"c","length":3} | get length, set length""");
    }

    [Fact]
    public void NoArgumentsStillCoercesAndWritesBackLength()
    {
        // ToLength("2.7") is 2, and Set(O, "length", 2) writes it back
        new Engine().Evaluate("""
            var o = { length: "2.7", 0: 1, 1: 2 };
            var r = Array.prototype.unshift.call(o);
            r + " " + o.length + " " + o[0] + o[1];
            """).AsString().Should().Be("2 2 12");
    }

    [Fact]
    public void NoArgumentsOnAnArrayLeavesHolesAndLength()
    {
        new Engine().Evaluate("""
            var a = [1, , 3];
            var r = a.unshift();
            r + " " + a.length + " " + (1 in a) + " " + a.join("-");
            """).AsString().Should().Be("3 3 false 1--3");
    }

    [Fact]
    public void NoArgumentsOnAFrozenArrayStillWritesLengthBack()
    {
        // Set(O, "length", len, true) is the one write left, and a frozen array rejects it, as Node does
        new Engine().Evaluate("""
            var a = Object.freeze([1, 2]);
            var name;
            try { a.unshift(); name = "ok"; } catch (e) { name = e.name; }
            name;
            """).AsString().Should().Be("TypeError");
    }

    [Fact]
    public void ArgumentsStillMoveEveryElementOnAProxy()
    {
        var engine = new Engine();
        engine.Execute(Setup);

        engine.Evaluate("var p = trace([1, 2]); Array.prototype.unshift.call(p, 0) + ' | ' + log.join(', ')").AsString()
            .Should().Be("3 | get length, has 1, get 1, set 2, has 0, get 0, set 1, set 0, set length");
    }

    [Fact]
    public void ArgumentsStillShiftTheDenseFastPath()
    {
        new Engine().Evaluate("var a = [3, 4]; var r = a.unshift(1, 2); r + ' ' + a.join(',')").AsString().Should().Be("4 1,2,3,4");
    }
}
