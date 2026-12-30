#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The steps of <c>RegExp.prototype[@@replace]</c> as the specification writes them, which run for a sticky pattern, a
/// replaced <c>exec</c>, a subclass and an object that is no RegExp. They put the result together in one builder while the
/// replacer, which is script, runs between the pieces. Every expected answer is Node 26's.
/// https://tc39.es/ecma262/#sec-regexp.prototype-@@replace
/// </summary>
public class RegExpGenericReplaceTests
{
    // with_ gives replace the matches it is told, each as its text and its index.
    private const string Helpers = """
        function with_(s, matches) {
            var i = 0;
            var r = { flags: 'g', lastIndex: 0, exec() { return i < matches.length ? { 0: matches[i][0], index: matches[i++][1], length: 1 } : null; } };
            return RegExp.prototype[Symbol.replace].call(r, s, (m, p) => '<' + p + '>');
        }
        """;

    [Theory]
    [InlineData("a sticky pattern", "'aab aa'.replace(/a/gy, m => '<' + m + '>') + '|' + 'baa'.replace(/a/gy, 'x') + '|' + 'aab'.replace(/(a)(b)?/gy, '[$1$2$&]')", "<a><a>b aa|baa|[aa][abab]")]
    [InlineData("a sticky pattern without g", "var r = /b/y; r.lastIndex = 2; 'abbb'.replace(r, m => '<' + m + '>') + r.lastIndex", "ab<b>b3")]
    [InlineData("a replaced exec", "var r = /a/g; r.exec = function (s) { return RegExp.prototype.exec.call(this, s); }; 'banana'.replace(r, (m, p) => p) + '|' + 'banana'.replace(r, '$`')", "b1n3n5|bbnbannbanan")]
    [InlineData("a subclass", "class R extends RegExp { exec(s) { var m = super.exec(s); if (m) m[0] = m[0].toUpperCase(); return m; } } 'banana'.replace(new R('an', 'g'), m => '<' + m + '>') + '|' + 'banana'.replace(new R('an', 'g'), '[$&]')", "b<AN><AN>a|b[AN][AN]a")]
    [InlineData("empty matches", """'abc'.replace(/(?:)/gy, '-') + '|' + 'a\u{1F600}b'.replace(/(?:)/guy, '-') + '|' + ''.replace(/(?:)/gy, 'x') + '|' + 'abc'.replace(/(?:)/gy, '')""", "-a-b-c-|-a-😀-b-|x|abc")]
    [InlineData("no match", "'abc'.replace(/x/gy, '-') + '|' + 'abc'.replace(/x/y, () => 'y') + '|' + ''.replace(/x/gy, '-')", "abc|abc|")]
    [InlineData("a match that ends the subject", "'abab'.replace(/ab/gy, m => m + 1) + '|' + 'ab'.replace(/ab/gy, '')", "ab1ab1|")]
    [InlineData("positions past the end, before zero and before the last one", "with_('abcdef', [['b', 1], ['x', 99], ['y', 2]]) + '|' + with_('abcdef', [['ab', -5], ['e', 4], ['c', 2]]) + '|' + with_('abcdef', [['abcdefghij', 3]]) + '|' + with_('abcdef', [['', 2], ['', 2]]) + '|' + with_('abcdef', [['', Infinity]]) + '|' + with_('abcdef', [['c', NaN]])", "a<1>cdef<6>|<0>cd<4>f|abc<3>|ab<2><2>cdef|abcdef<6>|<0>bcdef")]
    [InlineData("a replacer that runs a replace of its own", "'abab'.replace(/a|b/gy, m => 'xyxy'.replace(/x|y/gy, n => m + n)) + '|' + 'aa'.replace(/a/gy, m => 'b'.repeat(300).replace(/b/gy, 'c')).length", "axayaxaybxbybxbyaxayaxaybxbybxby|600")]
    [InlineData("a replacer that throws, and a replace after it", "var n = 0, out = ''; try { 'a'.repeat(1000).replace(/a/gy, () => { if (++n === 900) throw new Error('stop'); return 'bcd'; }); } catch (e) { out = e.message; } out + n + '|' + 'aba'.replace(/[ab]/gy, m => m + m)", "stop900|aabbaa")]
    [InlineData("a replacement whose conversion throws", "try { 'aa'.replace(/a/gy, () => ({ toString() { throw new Error('convert'); } })); } catch (e) { e.message + '|' + 'aa'.replace(/a/gy, () => ({ toString() { return 'c'; } })); }", "convert|cc")]
    public void TheResultIsThatOfTheSpecification(string what, string script, string expected)
    {
        var engine = new Engine();
        engine.Execute(Helpers);
        engine.Evaluate(script).AsString().Should().Be(expected, "of {0}", what);
    }

    // Step 14.i: a replacer function gets undefined for a group that took no part, and a replacement string puts nothing
    // there. The flags pick the engine: a pattern without u runs on .NET's.
    [Theory]
    [InlineData("g")]
    [InlineData("gu")]
    [InlineData("gy")]
    [InlineData("guy")]
    public void AGroupThatTookNoPartIsUndefinedForAReplacer(string flags)
    {
        var engine = new Engine();
        engine.SetValue("flags", flags);
        engine.Evaluate("""
            var types = [];
            var replaced = 'abaca'.replace(new RegExp('a(b)?(?<c>c)?', flags), (m, b, c, position, s, groups) => {
                types.push(typeof b + ' ' + typeof c + ' ' + typeof groups.c);
                return '[' + b + c + ']';
            });
            replaced + ' ' + types.join()
            """).AsString().Should().Be("[bundefined][undefinedc][undefinedundefined] string undefined undefined,undefined string string,undefined undefined undefined");
        engine.Evaluate("'abaca'.replace(new RegExp('a(b)?(c)?', flags), '[$1|$2]')").AsString().Should().Be("[b|][|c][|]");
    }

    // The builder starts with room for 256 characters and grows by doubling.
    [Theory]
    [InlineData(1)]
    [InlineData(85)]
    [InlineData(86)]
    [InlineData(170)]
    [InlineData(171)]
    [InlineData(5000)]
    public void AResultOfAnyLengthIsExact(int matches)
    {
        var engine = new Engine();
        engine.SetValue("n", matches);
        engine.Evaluate("'ab'.repeat(n).replace(/b/gy, 'x') === 'ab'.repeat(n)").AsBoolean().Should().BeTrue();
        engine.Evaluate("'ab'.repeat(n).replace(/ab/gy, m => m + 'c') === 'abc'.repeat(n)").AsBoolean().Should().BeTrue();
        engine.Evaluate("('ab'.repeat(n) + '-tail').replace(/(a)b/gy, 'b$1c') === 'bac'.repeat(n) + '-tail'").AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void EveryObservableStepKeepsItsOrder()
    {
        new Engine().Evaluate("""
            var log = [];
            var results = ['b', 'd'].map((c, k) => ({
                get length() { log.push(k + '.length'); return 2; },
                get 0() { log.push(k + '.0'); return c; },
                get index() { log.push(k + '.index'); return 2 * k + 1; },
                get 1() { log.push(k + '.1'); return c + c; },
                get groups() { log.push(k + '.groups'); return undefined; }
            }));
            var i = 0;
            var rx = { get flags() { log.push('flags'); return 'g'; }, set lastIndex(v) { log.push('lastIndex=' + v); }, exec() { log.push('exec'); return results[i++] ?? null; } };
            var replaced = RegExp.prototype[Symbol.replace].call(rx, 'abcde', (m, c, p) => { log.push('call ' + m + c + p); return { toString() { log.push('toString'); return '-'; } }; });
            replaced + ' ' + log.join()
            """).AsString().Should().Be(
            "a-c-e flags,lastIndex=0,exec,0.0,exec,1.0,exec," +
            "0.length,0.0,0.index,0.1,0.groups,call bbb1,toString,1.length,1.0,1.index,1.1,1.groups,call ddd3,toString");
    }

    [Fact]
    public void AReplaceEndedByALimitLeavesTheNextOneRight()
    {
        var engine = new Engine(options => options.MaxStatements(500));
        engine.Execute("function twice(m) { return m + m; }");

        var act = () => engine.Evaluate("'a'.repeat(5000).replace(/a/gy, twice)");
        act.Should().ThrowExactly<StatementsCountOverflowException>();

        engine.Evaluate("'a'.repeat(200).replace(/a/gy, twice) === 'a'.repeat(400)").AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void ASubstitutionPastTheLengthLimitIsACatchableRangeError()
    {
        new Engine().Evaluate("""
            var subject = 'x'.repeat(1 << 20), message = 'none';
            try { subject.replace(/x+/gy, '$&'.repeat(1024)); } catch (e) { message = e.constructor.name + ': ' + e.message; }
            message
            """).AsString().Should().Be("RangeError: Invalid string length");
    }
}
