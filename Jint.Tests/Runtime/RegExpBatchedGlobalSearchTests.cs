#nullable enable

using System.Text;
using System.Text.RegularExpressions;
using Jint.Runtime.RegExp;
using Jint.Runtime.RegExp.GregsEx;

namespace Jint.Tests.Runtime;

/// <summary>
/// A global <c>match</c> and a global <c>replace</c> with a plain string take their matches from the matcher a batch of
/// up to 32 at a time, where they once searched once per match. A batch is what makes those lanes faster and it is
/// invisible by design, so every group here pins an answer the per-match loop gave and the batch has to go on giving:
/// the matches either side of a batch's end, the empty match that ends a batch early and the code-point advance after
/// it, a sticky regexp that must not search past a gap, the legacy statics of the last match, <c>lastIndex</c>, and the
/// constraints and the timeout that now bound a batch rather than a match.
/// https://tc39.es/ecma262/#sec-regexp.prototype-@@match, https://tc39.es/ecma262/#sec-regexp.prototype-@@replace
/// <para>
/// The scripted cases carry what Node 26 answers for the same script, with every code unit above ASCII written as
/// <c>\uXXXX</c> so a lone surrogate and a pair read alike. The cases swept over a match count are built from the
/// subject, and agree with Node for every count they run.
/// </para>
/// </summary>
public class RegExpBatchedGlobalSearchTests
{
    // n matches, each told apart from the rest by its number, with text between them that a dropped or repeated match
    // would show in.
    private const string Subject = "const S = Array.from({ length: n }, (_, i) => 'k' + i + '<' + i + '>').join(''); ";

    private static string Run(string script, int n = 0)
    {
        var engine = new Engine();
        engine.SetValue("n", n);
        return AsciiOnly(engine.Evaluate(script).ToString());
    }

    private static string AsciiOnly(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (c < 0x7f)
            {
                builder.Append(c);
            }
            else
            {
                builder.Append("\\u").Append(((int) c).ToString("x4"));
            }
        }

        return builder.ToString();
    }

    private static string Quoted(IEnumerable<string> values) => "[" + string.Join(",", values.Select(v => "\"" + v + "\"")) + "]";

    private static string Repeat(string value, int count) => string.Concat(Enumerable.Repeat(value, count));

    // ---- a count of matches around a batch

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(33)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(65)]
    [TestCase(96)]
    [TestCase(97)]
    [TestCase(1000)]
    public void AGlobalMatchOfAnyCountReturnsEveryMatchInOrder(int matches)
    {
        var expected = matches == 0 ? "null" : Quoted(Enumerable.Range(0, matches).Select(i => $"<{i}>"));

        Run(Subject + """JSON.stringify(S.match(/<\d+>/g))""", matches).Should().Be(expected);
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(2)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(33)]
    [TestCase(63)]
    [TestCase(64)]
    [TestCase(65)]
    [TestCase(96)]
    [TestCase(97)]
    [TestCase(1000)]
    public void AGlobalReplaceOfAnyCountKeepsTheTextBetweenItsMatches(int matches)
    {
        // A replacement shorter than the match, none at all, and one longer than any of them.
        var shorter = string.Concat(Enumerable.Range(0, matches).Select(i => $"k{i}_"));
        var deleted = string.Concat(Enumerable.Range(0, matches).Select(i => $"k{i}"));
        var longer = string.Concat(Enumerable.Range(0, matches).Select(i => $"k{i}ABCDEFGHIJKLMNOP"));
        var expected = Quoted([shorter, deleted, longer]);

        Run(Subject + """JSON.stringify([S.replace(/<\d+>/g, '_'), S.replace(/<\d+>/g, ''), S.replace(/<\d+>/g, 'ABCDEFGHIJKLMNOP')])""", matches)
            .Should().Be(expected);
    }

    [TestCase(1)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(33)]
    [TestCase(64)]
    [TestCase(65)]
    [TestCase(1639)]
    public void ACaseInsensitiveGlobalReplaceOfAnyCountIsExact(int matches)
    {
        // The shape of a many-match replace over a long subject: /ZAB/gi over text that never repeats its own case.
        Run("""JSON.stringify([Array.from({ length: n }, (_, i) => i % 2 ? 'zab-' : 'ZaB-').join('').replace(/ZAB/gi, 'x')])""", matches)
            .Should().Be("[\"" + Repeat("x-", matches) + "\"]");
    }

    [TestCase(15)]
    [TestCase(16)]
    [TestCase(17)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(33)]
    public void NonEmptyAndEmptyMatchesTakeTurnsAcrossABatchsEnd(int pairs)
    {
        // 'ba' repeated: an empty match in front of every b and every a, so 2 * pairs + 1 matches in all, each empty
        // one the last of its batch. /a*/ finds the empty match, the a that follows it, then the empty one after that.
        var replaced = "-" + Repeat("b--", pairs);
        var matched = "[\"\"" + Repeat(",\"a\",\"\"", pairs) + "]";

        Run("""const S = 'ba'.repeat(n); JSON.stringify([S.replace(/a*/g, '-'), S.match(/a*/g)])""", pairs)
            .Should().Be("[\"" + replaced + "\"," + matched + "]");
    }

    [TestCase(30)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(63)]
    [TestCase(64)]
    public void ASubjectOfOnlyEmptyMatchesIsEveryOneOfThemAndTheEnd(int length)
    {
        // Every batch is one match long, because each match is empty.
        var replaced = "-" + Repeat("a-", length);
        var matched = "[\"\"" + Repeat(",\"\"", length) + "]";

        Run("const S = 'a'.repeat(n); JSON.stringify([S.replace(/x*/g, '-'), S.match(/x*/g)])", length)
            .Should().Be("[\"" + replaced + "\"," + matched + "]");
    }

    // ---- empty matches

    // an empty match is replaced in front of every code unit and after the last
    [TestCase("""JSON.stringify(['abc'.replace(/x*/g, '-')])""",
        """["-a-b-c-"]""")]
    // and matched the same way
    [TestCase("""JSON.stringify('abc'.match(/x*/g))""",
        """["","","",""]""")]
    // an empty subject matches once
    [TestCase("""JSON.stringify([''.replace(/x*/g, '-'), ''.match(/x*/g)])""",
        """["-",[""]]""")]
    // a non-empty match is followed by the empty match where it ended
    [TestCase("""JSON.stringify(['abc'.replace(/a*/g, '-'), 'abc'.match(/a*/g)])""",
        """["--b-c-",["a","","",""]]""")]
    // an empty match between two non-empty ones
    [TestCase("""JSON.stringify(['baaac'.replace(/a*/g, '-'), 'baaac'.match(/a*/g)])""",
        """["-b--c-",["","aaa","",""]]""")]
    // an anchor and a boundary match empty at fixed places
    [TestCase("""JSON.stringify(['abc'.replace(/$/g, '>'), 'abc'.replace(/^/g, '<'), 'ab cd'.replace(/\b/g, '|'), 'ab cd'.match(/\b/g)])""",
        """["abc>","<abc","|ab| |cd|",["","","",""]]""")]
    // a pattern that is only sometimes empty
    [TestCase("""JSON.stringify(['aXbX'.replace(/X|/g, '-'), 'aXbX'.match(/X|/g)])""",
        """["-a--b--",["","X","","X",""]]""")]
    // empty matches across a batch of 32: 17 non-empty and 18 empty matches
    [TestCase("""const S = 'ba'.repeat(17); JSON.stringify([S.replace(/a*/g, '-'), S.match(/a*/g)])""",
        """["-b--b--b--b--b--b--b--b--b--b--b--b--b--b--b--b--b--",["","a","","a","","a","","a","","a","","a","","a","","a","","a","","a","","a","","a","","a","","a","","a","","a","","a",""]]""")]
    // a lookbehind sees the whole subject, not a window of it
    [TestCase("""JSON.stringify(['abab'.replace(/(?<=a)/g, '|'), 'abab'.match(/(?<=a)/g), 'abab'.replace(/(?<=a)b/g, '|')])""",
        """["a|ba|b",["",""],"a|a|"]""")]
    // a replacement may be longer than its match, or empty
    [TestCase("""JSON.stringify(['ab'.replace(/./g, 'xy'), 'ab'.replace(/(?:)/g, '')])""",
        """["xyxy","ab"]""")]
    public void AnEmptyMatchAdvancesTheSearchAsTheLoopDoes(string script, string expected)
    {
        Run(script).Should().Be(expected);
    }

    // ---- empty matches between surrogate pairs

    // under u an empty match advances by a code point
    [TestCase("""JSON.stringify(['\u{1F600}\u{1F601}'.replace(/(?:)/gu, '-'), '\u{1F600}\u{1F601}'.match(/(?:)/gu)])""",
        """["-\ud83d\ude00-\ud83d\ude01-",["","",""]]""")]
    // under v too
    [TestCase("""JSON.stringify(['\u{1F600}\u{1F601}'.replace(/(?:)/gv, '-'), '\u{1F600}\u{1F601}'.match(/(?:)/gv)])""",
        """["-\ud83d\ude00-\ud83d\ude01-",["","",""]]""")]
    // without u it splits the pair
    [TestCase("""JSON.stringify(['\u{1F600}\u{1F601}'.replace(/(?:)/g, '-'), '\u{1F600}\u{1F601}'.match(/(?:)/g)])""",
        """["-\ud83d-\ude00-\ud83d-\ude01-",["","","","",""]]""")]
    // a lone surrogate is its own code point
    [TestCase("""JSON.stringify(['\ud83d'.replace(/(?:)/gu, '-'), 'a\ude00b'.replace(/(?:)/gu, '-'), '\ud83da'.match(/(?:)/gu)])""",
        """["-\ud83d-","-a-\ude00-b-",["","",""]]""")]
    // a high surrogate at the very end is never half a pair
    [TestCase("""JSON.stringify(['a\ud83d'.replace(/(?:)/gu, '-'), 'a\ud83d'.match(/(?:)/gu)])""",
        """["-a-\ud83d-",["","",""]]""")]
    // a dot matches a whole pair under u and half of one without it
    [TestCase("""JSON.stringify(['a\u{1F600}b'.replace(/./gu, '-'), 'a\u{1F600}b'.replace(/./g, '-'), 'a\u{1F600}b'.match(/./gu)])""",
        """["---","----",["a","\ud83d\ude00","b"]]""")]
    // a pair that is only sometimes matched whole
    [TestCase("""JSON.stringify(['\u{1F600}a\u{1F601}'.replace(/\u{1F600}?/gu, '-'), '\u{1F600}a\u{1F601}'.match(/\u{1F600}?/gu)])""",
        """["--a-\ud83d\ude01-",["\ud83d\ude00","","",""]]""")]
    public void AnEmptyMatchAdvancesByCodePointUnderUAndVAndByCodeUnitWithoutThem(string script, string expected)
    {
        Run(script).Should().Be(expected);
    }

    [TestCase(15)]
    [TestCase(16)]
    [TestCase(17)]
    [TestCase(31)]
    [TestCase(32)]
    [TestCase(33)]
    public void TheAdvanceStaysOnCodePointsAcrossABatchsEnd(int pairs)
    {
        // pairs + 1 empty matches under u, 2 * pairs + 1 without it: each one ends its own batch.
        var withU = "-" + Repeat("\\ud83d\\ude00-", pairs);
        var withoutU = "-" + Repeat("\\ud83d-\\ude00-", pairs);

        Run("""const S = '\u{1F600}'.repeat(n); JSON.stringify([S.replace(/(?:)/gu, '-'), S.match(/(?:)/gu).length, S.replace(/(?:)/g, '-'), S.match(/(?:)/g).length])""", pairs)
            .Should().Be($"[\"{withU}\",{pairs + 1},\"{withoutU}\",{2 * pairs + 1}]");
    }

    [TestCase(31)]
    [TestCase(32)]
    [TestCase(33)]
    [TestCase(64)]
    [TestCase(65)]
    public void AWholePairIsOneMatchUnderUAcrossABatchsEnd(int pairs)
    {
        // Under u a dot matches a whole pair, so each of these is one match; without it, two.
        Run("""const S = '\u{1F600}'.repeat(n); JSON.stringify([S.replace(/./gu, '-'), S.match(/./gu).length, S.replace(/./g, '-'), S.match(/./g).length])""", pairs)
            .Should().Be($"[\"{Repeat("-", pairs)}\",{pairs},\"{Repeat("-", 2 * pairs)}\",{2 * pairs}]");
    }

    // ---- sticky

    // a sticky global match ends at the first position that does not match
    [TestCase("""JSON.stringify(['aaabaa'.match(/a/gy), 'baaa'.match(/a/gy), 'aaa'.match(/a/gy)])""",
        """[["a","a","a"],null,["a","a","a"]]""")]
    // and so does the replace
    [TestCase("""JSON.stringify(['aaabaa'.replace(/a/gy, 'x'), 'baaa'.replace(/a/gy, 'x')])""",
        """["xxxbaa","baaa"]""")]
    // an empty sticky match is found at every position
    [TestCase("""JSON.stringify(['abc'.match(/x*/gy), 'abc'.replace(/x*/gy, '-')])""",
        """[["","","",""],"-a-b-c-"]""")]
    // a global regexp is searched from zero even when it is sticky, and ends at zero
    [TestCase("""const re = /a/gy; re.lastIndex = 2; const m = 'aaaa'.match(re); JSON.stringify([m, re.lastIndex])""",
        """[["a","a","a","a"],0]""")]
    // a non-global sticky replace starts at lastIndex and moves it
    [TestCase("""const re = /a/y; const r1 = 'aab'.replace(re, 'x'); const i1 = re.lastIndex; const r2 = 'aab'.replace(re, 'x'); JSON.stringify([r1, i1, r2, re.lastIndex])""",
        """["xab",1,"axb",2]""")]
    // a sticky unicode pattern advances by code point
    [TestCase("""JSON.stringify(['\u{1F600}\u{1F601}'.match(/(?:)/gyu), '\u{1F600}\u{1F601}'.replace(/(?:)/gyu, '-')])""",
        """[["","",""],"-\ud83d\ude00-\ud83d\ude01-"]""")]
    public void AStickyGlobalRegExpStopsAtTheFirstPositionThatDoesNotMatch(string script, string expected)
    {
        Run(script).Should().Be(expected);
    }

    [TestCase(31)]
    [TestCase(32)]
    [TestCase(33)]
    [TestCase(64)]
    [TestCase(65)]
    public void AStickyGlobalMatchOfAnyCountStopsAtTheGap(int matches)
    {
        // n matches, a gap, then n more that a forward search would find and a sticky one must not.
        Run("""const S = 'a'.repeat(n) + 'b' + 'a'.repeat(n); const re = /a/gy; const m = S.match(re); JSON.stringify([m.length, new Set(m).size, re.lastIndex, S.replace(/a/gy, 'x') === 'x'.repeat(n) + 'b' + 'a'.repeat(n)])""", matches)
            .Should().Be($"[{matches},1,0,true]");
    }

    // ---- the legacy statics

    // a global replace of a few matches reports the last
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'a1b2c3'.replace(/\d/g, '#'); all()""",
        """["","","3","","a1b2c","","a1b2c3"]""")]
    // a global match of a few matches reports the last
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'a1b2c3'.match(/\d/g); all()""",
        """["","","3","","a1b2c","","a1b2c3"]""")]
    // a capture of the last match
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'a1b2c3'.replace(/([a-z])(\d)/g, '#'); all()""",
        """["c","3","c3","3","a1b2","","a1b2c3"]""")]
    // and of a match
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'a1b2c3'.match(/([a-z])(\d)/g); all()""",
        """["c","3","c3","3","a1b2","","a1b2c3"]""")]
    // a capture that took no part in the last match
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'a1b2c'.replace(/([a-z])(\d)?/g, '#'); all()""",
        """["c","","c","","a1b2","","a1b2c"]""")]
    // the last match is an empty one
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'abc'.replace(/x*/g, '-'); all()""",
        """["","","","","abc","","abc"]""")]
    // and in a match
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'abc'.match(/x*/g); all()""",
        """["","","","","abc","","abc"]""")]
    // the last match is an empty one after non-empty ones
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'xaxa'.replace(/a|$/g, '-'); all()""",
        """["","","","","xaxa","","xaxa"]""")]
    // and in a match with a capture
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'xaxa'.match(/(a)|$/g); all()""",
        """["","","","","xaxa","","xaxa"]""")]
    // no match at all leaves the previous statics
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'abc'.replace(/q/g, '-'); all()""",
        """["z","y","zy","y","x","!","xzy!"]""")]
    // and a match
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'abc'.match(/q/g); all()""",
        """["z","y","zy","y","x","!","xzy!"]""")]
    // a sticky global match reports its last match
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'aab'.match(/(a)/gy); all()""",
        """["a","","a","a","a","b","aab"]""")]
    // the statics of a unicode match are cut on code points
    [TestCase("""var all = () => JSON.stringify([RegExp.$1, RegExp.$2, RegExp.lastMatch, RegExp.lastParen, RegExp.leftContext, RegExp.rightContext, RegExp.input]); /(z)(y)/.exec('xzy!'); 'a\u{1F600}b\u{1F600}c'.match(/(\u{1F600})/gu); all()""",
        """["\ud83d\ude00","","\ud83d\ude00","\ud83d\ude00","a\ud83d\ude00b","c","a\ud83d\ude00b\ud83d\ude00c"]""")]
    public void TheLegacyStaticsReportTheLastMatchOfABatchedSearch(string script, string expected)
    {
        Run(script).Should().Be(expected);
    }

    [TestCase(1, true)]
    [TestCase(31, true)]
    [TestCase(32, true)]
    [TestCase(33, true)]
    [TestCase(64, true)]
    [TestCase(65, true)]
    [TestCase(1, false)]
    [TestCase(31, false)]
    [TestCase(32, false)]
    [TestCase(33, false)]
    [TestCase(64, false)]
    [TestCase(65, false)]
    public void TheLegacyStaticsOfAnyCountOfMatchesReportTheLastOne(int matches, bool withCapture)
    {
        // The last match is the batch's last when the count is a multiple of 32, and the first of a new batch when it is
        // one more; the statics must name it either way. A pattern without a capture is recorded as a range, one with a
        // capture as the search that finds it.
        var pattern = withCapture ? "/(a)b/g" : "/ab/g";
        var all = "JSON.stringify([RegExp.$1, RegExp.lastMatch, RegExp.leftContext, RegExp.rightContext, RegExp.input.length])";
        var expected = $"[\"{(withCapture ? "a" : "")}\",\"ab\",\"{Repeat("ab", matches - 1)}\",\"tail\",{2 * matches + 4}]";

        Run($"const S = 'ab'.repeat(n) + 'tail'; S.replace({pattern}, 'X'); {all}", matches).Should().Be(expected, "after replace");
        Run($"const S = 'ab'.repeat(n) + 'tail'; S.match({pattern}); {all}", matches).Should().Be(expected, "after match");
    }

    // ---- lastIndex

    // lastIndex is zero after a global replace whatever it was before
    [TestCase("""const re = /a/g; re.lastIndex = 5; const r = 'a'.repeat(40).replace(re, 'x'); JSON.stringify([r.length, re.lastIndex])""",
        """[40,0]""")]
    // and after a global match
    [TestCase("""const re = /a/g; re.lastIndex = 5; const m = 'a'.repeat(40).match(re); JSON.stringify([m.length, re.lastIndex])""",
        """[40,0]""")]
    // and after one that matches nothing, or an empty subject
    [TestCase("""const re = /a/g; re.lastIndex = 5; 'bbb'.replace(re, 'x'); const i1 = re.lastIndex; re.lastIndex = 5; 'bbb'.match(re); const i2 = re.lastIndex; re.lastIndex = 5; ''.replace(re, 'x'); JSON.stringify([i1, i2, re.lastIndex])""",
        """[0,0,0]""")]
    // after empty matches too
    [TestCase("""const re = /x*/g; re.lastIndex = 5; 'abc'.replace(re, '-'); const i1 = re.lastIndex; re.lastIndex = 5; 'abc'.match(re); JSON.stringify([i1, re.lastIndex])""",
        """[0,0]""")]
    // a non-global regexp keeps its lastIndex
    [TestCase("""const re = /a/; re.lastIndex = 5; 'aaa'.replace(re, 'x'); const i1 = re.lastIndex; 'aaa'.match(re); JSON.stringify([i1, re.lastIndex])""",
        """[5,5]""")]
    public void LastIndexIsZeroAfterAGlobalSearchAndUntouchedAfterANonGlobalOne(string script, string expected)
    {
        Run(script).Should().Be(expected);
    }

    // ---- the replacement

    // a replacement without $ is inserted as it is
    [TestCase("""JSON.stringify(['a-b-c'.replace(/-/g, '\\'), 'a-b-c'.replace(/-/g, ''), 'a-b-c'.replace(/-/g, '--'), 'a-b-c'.replace(/-/g, '\n'), 'a-b-c'.replace(/-/g, '<&>'), 'a-b-c'.replace(/-/g, '%24')])""",
        """["a\\b\\c","abc","a--b--c","a\nb\nc","a<&>b<&>c","a%24b%24c"]""")]
    // a replacement that is not a string is converted once
    [TestCase("""let calls = 0; const rep = { toString() { calls++; return 'x'; } }; JSON.stringify(['a-b-c'.replace(/-/g, rep), calls])""",
        """["axbxc",1]""")]
    // a replacement of $ patterns takes the other lane and agrees where the two overlap
    [TestCase("""JSON.stringify(['a-b-c'.replace(/-/g, '[$&]'), 'a-b-c'.replace(/-/g, '$$'), 'a-b-c'.replace(/(-)/g, '[$1]'), 'a-b-c'.replace(/-/g, () => '+')])""",
        """["a[-]b[-]c","a$b$c","a[-]b[-]c","a+b+c"]""")]
    // flags other than g and u do not change what is replaced
    [TestCase("""JSON.stringify(['aAbB'.replace(/a/gi, 'x'), 'a\nb\nc'.replace(/^/gm, '>'), 'a\nb'.replace(/./gs, '-'), 'a\nb'.replace(/./g, '-')])""",
        """["xxbB",">a\n>b\n>c","---","-\n-"]""")]
    // a replace over a string subject object
    [TestCase("""JSON.stringify([String.prototype.replace.call(new String('a-b-c'), /-/g, '+'), RegExp.prototype[Symbol.replace].call(/-/g, 'a-b-c', '+')])""",
        """["a+b+c","a+b+c"]""")]
    public void AReplacementWithoutDollarPatternsIsInsertedAsItIs(string script, string expected)
    {
        Run(script).Should().Be(expected);
    }

    // ---- a replace that stops at its first match

    // a replace without g stops at its first match
    [TestCase("""JSON.stringify(['a-b-a'.replace(/a/, 'X'), 'a-b-a'.replace(/-/, ''), 'abc'.replace(/c/, 'X'), 'a'.replace(/a/, '')])""",
        """["X-b-a","ab-a","abX",""]""")]
    // an empty first match is inserted where it is found
    [TestCase("""JSON.stringify(['abc'.replace(/x*/, '-'), 'abc'.replace(/$/, '-'), ''.replace(/x*/, '-')])""",
        """["-abc","abc-","-"]""")]
    // a replace with no match returns the subject
    [TestCase("""JSON.stringify(['abc'.replace(/x/, '-'), 'abc'.replace(/x/g, '-')])""",
        """["abc","abc"]""")]
    // the first match is found from index zero whatever lastIndex says, and lastIndex is left alone
    [TestCase("""const re = /a/; re.lastIndex = 3; JSON.stringify(['aaaa'.replace(re, 'x'), re.lastIndex])""",
        """["xaaa",3]""")]
    // a replace without g under u keeps a pair whole
    [TestCase("""JSON.stringify(['\u{1F600}a'.replace(/(?:)/u, '-'), '\u{1F600}a'.replace(/./u, '-'), '\u{1F600}a'.replace(/./, '-')])""",
        """["-\ud83d\ude00a","-a","-\ude00a"]""")]
    public void AReplaceWithoutGStopsAtItsFirstMatch(string script, string expected)
    {
        Run(script).Should().Be(expected);
    }

    // ---- the result's buffer

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(255)]
    [TestCase(256)]
    [TestCase(257)]
    [TestCase(258)]
    [TestCase(511)]
    [TestCase(512)]
    [TestCase(513)]
    [TestCase(4096)]
    [TestCase(65536)]
    [TestCase(65537)]
    [TestCase(100_000)]
    public void AReplaceOverASubjectOfAnyLengthIsExactWhateverItsReplacementLength(int length)
    {
        // Subjects either side of the length a result starts on the stack up to (256 chars), of the pool's power-of-two
        // sizes and past them, with a replacement that shrinks the subject, keeps its length and outgrows it.
        var subject = Repeat("a-", (length + 1) / 2).Substring(0, length);
        var first = subject.IndexOf('-');
        var expected = Quoted([
            subject.Replace("-", ""),
            subject.Replace("-", "="),
            subject.Replace("-", "<<<<<<<<>>>>>>>>"),
            first < 0 ? subject : subject.Substring(0, first) + "<<<<<<<<>>>>>>>>" + subject.Substring(first + 1)
        ]);

        var engine = new Engine();
        engine.SetValue("S", subject);

        engine.Evaluate("""JSON.stringify([S.replace(/-/g, ''), S.replace(/-/g, '='), S.replace(/-/g, '<<<<<<<<>>>>>>>>'), S.replace(/-/, '<<<<<<<<>>>>>>>>')])""")
            .ToString().Should().Be(expected);
    }

    [TestCase(10)]
    [TestCase(300)]
    [TestCase(1_000_000)]
    public void AReplaceThatFindsNothingReturnsTheSubjectWhateverItsLength(int length)
    {
        var engine = new Engine();
        engine.SetValue("S", new string('a', length));

        engine.Evaluate("""[S.replace(/b/g, 'x') === S, S.replace(/b/, 'x') === S, S.replace(/b/g, '') === S].join()""")
            .ToString().Should().Be("true,true,true");
    }

    // ---- constraints and the timeout

    [TestCase("""small.replace(/a/g, 'b')""", """big.replace(/a/g, 'b')""")]
    [TestCase("""small.match(/a/g)""", """big.match(/a/g)""")]
    [TestCase("""small.replace(/(a)/g, 'b')""", """big.replace(/(a)/g, 'b')""")]
    public void ABatchedSearchChecksTheConstraintsEveryIntervalOfMatches(string smallScript, string bigScript)
    {
        const int Big = 25_000;
        var constraint = new CountingConstraint();
        var engine = new Engine(options => options.AddConstraint(constraint));
        engine.Execute($"var small = 'a'.repeat(5000); var big = 'a'.repeat({Big});");

        constraint.Count = 0;
        engine.Execute(smallScript);
        var baseline = constraint.Count;

        constraint.Count = 0;
        engine.Execute(bigScript);

        // The same statement ran either way; what the larger subject adds is the search's own checks, one per
        // Engine.ConstraintCheckInterval matches, which fall inside a batch and not on its edge.
        (constraint.Count - baseline).Should().Be(Big / Engine.ConstraintCheckInterval);
    }

    [TestCase(10)]
    [TestCase(32)]
    [TestCase(40)]
    public void ASearchThatTimesOutAfterSomeMatchesStillEndsInTheTimeout(int matchesBefore)
    {
        // The matches before the catastrophic tail are found, as a batch that ends where the search fails; the next
        // search starts at the tail and gives up as one would that started there.
        var timeout = TimeSpan.FromMilliseconds(50);
        var engine = new Engine(options => options.Constraints.RegexTimeout = timeout);
        engine.SetValue("S", new string('x', matchesBefore) + new string('a', 64) + "b");

        foreach (var script in new[] { "S.replace(/x|(?:(?=a)a|aa)+c/g, '-')", "S.match(/x|(?:(?=a)a|aa)+c/g)" })
        {
            var act = () => engine.Execute(script);
            act.Should().ThrowExactly<RegexMatchTimeoutException>().Which.MatchTimeout.Should().Be(timeout, script);
        }
    }

    /// <summary>
    /// The engine's time limit and cancellation are looked at between two batches, so slow matches must not wait for
    /// 32 of their kind. What ends the batch is the work it did, not a clock, so the count is the same everywhere.
    /// </summary>
    [TestCase("!", 32)]
    [TestCase("(?:a|a)+b|!", 1)]
    public void ABatchEndsAtTheMatchThatMadeItSlow(string pattern, int expected)
    {
        var subject = Repeat(new string('a', 18) + "!", 40) + "b";
        var matcher = JintRegExpEngine.Compile(pattern, RegExpFlags.None);

        matcher.FindRanges(subject, 0, timeout: null, new RegexMatchRange[32]).Should().Be(expected);
    }

    private sealed class CountingConstraint : Constraint
    {
        public int Count;

        public override void Check() => Count++;

        public override void Reset()
        {
        }
    }
}
