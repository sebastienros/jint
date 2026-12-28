#nullable enable

using System.Text.RegularExpressions;

namespace Jint.Tests.Runtime;

/// <summary>
/// <c>RegExp.prototype[@@split]</c> (https://tc39.es/ecma262/#sec-regexp.prototype-%25symbol.split%25) with a splitter that a
/// species constructor of a script returned. All expected values were produced by Node 26.
/// </summary>
public class RegExpSplitSpeciesTests
{
    private static string Evaluate(string source) => new Engine().Evaluate(source).AsString();

    [Theory]
    // 19. The splitter is whatever the species constructor returned: its lastIndex is set before each exec and is the end of
    // the match afterwards, so a splitter that is not sticky finds a match ahead and leaves lastIndex where it was set
    // (sebastienros/jint#5191).
    [InlineData("""
        (() => { class Separator extends RegExp {
            static get [Symbol.species]() { return function (p, f) { return new RegExp(p, f.replace('y', '')); }; } }
          return JSON.stringify('a1b2c'.split(new Separator('[0-9]'))); })()
        """, """["a","1","b","2","c"]""")]
    [InlineData("""splitWith(/\d/, 'a1b2c')""", """[["a","1","b","2","c"],4]""")]
    [InlineData("""splitWith(/(\d)/, 'a1b2c')""", """[["a","1","1","1","b","1","2","1","c"],4]""")]
    [InlineData("""splitWith(/x/, '')""", """[[""],0]""")]
    [InlineData("""splitWith(/(?:)/, '')""", "[[],0]")]
    // g moves lastIndex as y does, and still finds a match ahead
    [InlineData("""splitWith(/\d/g, 'a1b2c')""", """[["","","c"],0]""")]
    // the lastIndex of a sticky splitter is visible to a script that kept it
    [InlineData("""splitWith(/\d/y, 'a1')""", """[["a",""],2]""")]
    [InlineData("""splitWith(/\d/y, 'a1b2c', 1)""", """[["a"],2]""")]
    [InlineData("""splitWith(/\d/y, 'a1b2c')""", """[["a","b","c"],0]""")]
    [InlineData("""(() => { try { return splitWith(Object.freeze(/\d/y), 'a1b2c'); } catch (e) { return e.constructor.name; } })()""", "TypeError")]
    public void TheSplitterOfTheSpeciesConstructorIsMatchedAtEachPosition(string script, string expected)
    {
        Evaluate("""
            function splitWith(splitter, subject, limit) {
              const re = /ignored/;
              re.constructor = { [Symbol.species]: function () { return splitter; } };
              return JSON.stringify([subject.split(re, limit), splitter.lastIndex]);
            }

            """ + script).Should().Be(expected);
    }

    [Fact]
    public void ASplitterTheHostMadeFromARegexIsMatchedAtEachPositionToo()
    {
        var engine = new Engine();
        engine.SetValue("splitter", new Regex("[0-9]"));

        engine.Evaluate("""
            const re = /ignored/;
            re.constructor = { [Symbol.species]: function () { return splitter; } };
            JSON.stringify('a1b2c'.split(re));
            """).AsString().Should().Be("""["a","1","b","2","c"]""");
    }
}
