#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>Array.prototype</c> is an Array exotic object itself, so an assignment to its <c>length</c> ends in
/// <see href="https://tc39.es/ecma262/#sec-arraysetlength">ArraySetLength</see>, which deletes every element at or past
/// the new length. The member-write lanes stored the number and left the elements (sebastienros/jint#4981).
/// <para>
/// A state is <c>length:indexes that exist:what a hole at index 3 reads</c>. Expected values are Node's.
/// </para>
/// </summary>
public class ArrayPrototypeLengthWriteTests
{
    private const string Helpers = """
        var AP = Array.prototype;
        function fill() { for (var i = 0; i < 4; i++) AP[i] = 'abcd'[i]; }
        function state() {
          var s = AP.length + ':';
          for (var i = 0; i < 8; i++) if (i in AP) s += i;
          return s + ':' + [, , , ,][3];
        }
        function lockIndexOne() { Object.defineProperty(AP, 1, { value: 'b', writable: true, enumerable: true, configurable: false }); }
        """;

    private static string Run(string body, bool strict = false)
    {
        var engine = new Engine();
        engine.Execute(Helpers);
        return engine.Evaluate("(function () { " + (strict ? "'use strict'; " : "") + body + " })()").ToString();
    }

    [Fact]
    public void TheReportedScriptLeavesNoElementBehind()
    {
        var engine = new Engine();

        engine.Evaluate("""
            Array.prototype[1] = 'inherited';
            Array.prototype.length = 0;
            [1 in Array.prototype, Array.prototype.length, [, ,][1]].join();
            """).ToString().Should().Be("false,0,");
    }

    [Theory]
    [InlineData("AP.length = 1;", "1:0:undefined")]
    [InlineData("AP['length'] = 1;", "1:0:undefined")]
    [InlineData("var k = 'length'; AP[k] = 1;", "1:0:undefined")]
    [InlineData("AP.length = '1';", "1:0:undefined")]
    [InlineData("AP.length = { valueOf: function () { return 1; } };", "1:0:undefined")]
    [InlineData("AP.length--;", "3:012:undefined")]
    [InlineData("--AP.length;", "3:012:undefined")]
    [InlineData("AP.length -= 2;", "2:01:undefined")]
    [InlineData("AP['length'] -= 2;", "2:01:undefined")]
    [InlineData("AP.length &&= 1;", "1:0:undefined")]
    [InlineData("[AP.length] = [1];", "1:0:undefined")]
    [InlineData("({ a: AP.length } = { a: 1 });", "1:0:undefined")]
    [InlineData("({ a: AP.length = 1 } = {});", "1:0:undefined")]
    [InlineData("for (AP.length of [2, 1]);", "1:0:undefined")]
    [InlineData("for (AP.length in { 1: 0 });", "1:0:undefined")]
    [InlineData("Reflect.set(AP, 'length', 1);", "1:0:undefined")]
    [InlineData("Object.assign(AP, { length: 1 });", "1:0:undefined")]
    [InlineData("Object.defineProperty(AP, 'length', { value: 1 });", "1:0:undefined")]
    [InlineData("AP.length++;", "5:0123:d")]
    [InlineData("AP.length += 1;", "5:0123:d")]
    [InlineData("AP.length = 4;", "4:0123:d")]
    [InlineData("AP.length ??= 1;", "4:0123:d")]
    [InlineData("AP.length ||= 1;", "4:0123:d")]
    public void EveryWriteDeletesTheElementsPastTheNewLength(string write, string expected)
    {
        Run("fill(); " + write + " return state();").Should().Be(expected);
        Run("fill(); " + write + " return state();", strict: true).Should().Be(expected);
    }

    [Fact]
    public void AWithScopeWriteDeletesTheElementsPastTheNewLength()
    {
        Run("fill(); with (AP) { length = 1; } return state();").Should().Be("1:0:undefined");
    }

    /// <summary>The site has cached the descriptor from its second pass on.</summary>
    [Theory]
    [InlineData("AP.length = i;", "0::undefined|1:0:undefined|2:01:undefined|3:012:undefined")]
    [InlineData("AP.length -= i;", "4:0123:d|3:012:undefined|2:01:undefined|1:0:undefined")]
    [InlineData("AP.length--;", "3:012:undefined|3:012:undefined|3:012:undefined|3:012:undefined")]
    [InlineData("[AP.length] = [i];", "0::undefined|1:0:undefined|2:01:undefined|3:012:undefined")]
    [InlineData("for (AP.length of [i]);", "0::undefined|1:0:undefined|2:01:undefined|3:012:undefined")]
    public void AWarmedSiteDeletesTheElementsPastTheNewLength(string write, string expected)
    {
        var body = "var seen = []; for (var i = 0; i < 4; i++) { fill(); " + write + " seen.push(state()); } return seen.join('|');";

        // seen.push goes to seen's own indexes, so an element of Array.prototype does not reach the joined text.
        Run(body).Should().Be(expected);
        Run(body, strict: true).Should().Be(expected);
    }

    [Fact]
    public void ASiteWarmedOnOtherReceiversDeletesTheElementsPastTheNewLength()
    {
        Run("""
            function set(o, n) { o.length = n; }
            var seen = [];
            for (var i = 0; i < 3; i++) {
              fill();
              set({ length: 9 }, 1);
              set(AP, i);
              seen.push(state());
              set([1, 2, 3], i);
            }
            return seen.join('|');
            """).Should().Be("0::undefined|1:0:undefined|2:01:undefined");
    }

    [Fact]
    public void APreparedScriptDeletesTheElementsPastTheNewLengthOnEveryEngine()
    {
        var prepared = Engine.PrepareScript(Helpers + """
            var seen = [];
            for (var i = 0; i < 3; i++) { fill(); AP.length = i; seen.push(state()); }
            seen.join('|');
            """);

        for (var i = 0; i < 2; i++)
        {
            new Engine().Evaluate(prepared).ToString().Should().Be("0::undefined|1:0:undefined|2:01:undefined");
        }
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("4294967296")]
    [InlineData("NaN")]
    [InlineData("'x'")]
    public void AnInvalidLengthThrowsRangeErrorAndChangesNothing(string value)
    {
        var body = "fill(); try { AP.length = " + value + "; } catch (e) { return e.name + ' ' + state(); } return 'no throw ' + state();";

        Run(body).Should().Be("RangeError 4:0123:d");
        Run(body, strict: true).Should().Be("RangeError 4:0123:d");
    }

    [Fact]
    public void TheAssignmentsValueIsTheRightHandSideAndTheLengthIsANumber()
    {
        Run("fill(); var v = AP.length = '2'; return typeof v + ' ' + typeof AP.length + ' ' + AP.length;").Should().Be("string number 2");
    }

    /// <summary>
    /// The deletion runs from the end and stops at the first element that cannot be deleted; the length becomes one more
    /// than that index and the write reports false (https://tc39.es/ecma262/#sec-arraysetlength step 17).
    /// </summary>
    [Theory]
    [InlineData("AP.length = 0;")]
    [InlineData("AP.length -= 3;")]
    [InlineData("[AP.length] = [0];")]
    public void AnElementThatCannotBeDeletedStopsTheTruncation(string write)
    {
        Run("fill(); lockIndexOne(); " + write + " return state();").Should().Be("2:01:undefined");
        Run("fill(); lockIndexOne(); try { " + write + " } catch (e) { return e.name + ' ' + state(); } return 'no throw';", strict: true)
            .Should().Be("TypeError 2:01:undefined");
    }

    [Fact]
    public void ReflectSetReportsATruncationThatStopped()
    {
        Run("fill(); lockIndexOne(); return Reflect.set(AP, 'length', 0) + ' ' + state();").Should().Be("false 2:01:undefined");
    }

    [Fact]
    public void ANonWritableLengthRefusesTheWrite()
    {
        const string Setup = "fill(); Object.defineProperty(AP, 'length', { writable: false }); ";

        Run(Setup + "AP.length = 1; AP.length--; return state();").Should().Be("4:0123:d");
        Run(Setup + "try { AP.length = 1; } catch (e) { return e.name + ' ' + state(); } return 'no throw';", strict: true).Should().Be("TypeError 4:0123:d");
    }

    /// <summary>A redefinition writes into the same descriptor or replaces it; an assignment after it still truncates.</summary>
    [Theory]
    [InlineData("Object.defineProperty(AP, 'length', { value: 3 });", "1:0:undefined")]
    [InlineData("Object.defineProperty(AP, 'length', { value: 4, writable: true, enumerable: false, configurable: false });", "1:0:undefined")]
    [InlineData("Object.preventExtensions(AP);", "1:0:undefined")]
    [InlineData("Object.seal(AP);", "4:0123:d")]
    [InlineData("Object.freeze(AP);", "4:0123:d")]
    public void AWriteAfterARedefinitionAnswersAsBefore(string redefine, string expected)
    {
        Run("fill(); " + redefine + " AP.length = 1; return state();").Should().Be(expected);
    }

    [Fact]
    public void AWriteAfterARestoredGlobalSnapshotDeletesTheElementsPastTheNewLength()
    {
        var engine = new Engine();
        engine.Execute(Helpers);
        var snapshot = engine.Advanced.CaptureGlobalSnapshot();

        for (var i = 0; i < 2; i++)
        {
            engine.Evaluate("fill(); AP.length = 1; state();").ToString().Should().Be("1:0:undefined");
            engine.Advanced.RestoreGlobalSnapshot(snapshot);
        }
    }

    [Fact]
    public void TheDescriptorScriptSeesIsUnchanged()
    {
        Run("AP.length = 0; return JSON.stringify(Object.getOwnPropertyDescriptor(AP, 'length'));")
            .Should().Be("""{"value":0,"writable":true,"enumerable":false,"configurable":false}""");
    }

    /// <summary>
    /// A receiver that only inherits <c>length</c> gets a data property of its own
    /// (https://tc39.es/ecma262/#sec-ordinarysetwithowndescriptor step 2.e), and <c>Array.prototype</c> keeps its state.
    /// </summary>
    [Theory]
    [InlineData("var o = Object.create(AP); o.length = 1;", "1")]
    [InlineData("var o = Object.create(AP); o['length'] = 1;", "1")]
    [InlineData("var o = Object.create(AP); o.length -= 1;", "3")]
    [InlineData("var o; for (var i = 0; i < 4; i++) { o = Object.create(AP); o.length = i; }", "3")]
    [InlineData("function C() { this.length = 1; } C.prototype = AP; var o; for (var i = 0; i < 4; i++) o = new C();", "1")]
    public void AnInheritingObjectGetsItsOwnLength(string write, string expected)
    {
        Run("fill(); " + write + " var d = Object.getOwnPropertyDescriptor(o, 'length'); return [d.value, d.writable, d.enumerable, d.configurable, state()].join();")
            .Should().Be(expected + ",true,true,true,4:0123:d");
    }

    [Fact]
    public void AnInheritingObjectCannotShadowANonWritableLength()
    {
        Run("fill(); Object.defineProperty(AP, 'length', { writable: false }); var o = Object.create(AP); o.length = 1; return o.hasOwnProperty('length') + ' ' + state();")
            .Should().Be("false 4:0123:d");
    }
}
