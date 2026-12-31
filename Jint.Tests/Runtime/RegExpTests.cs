using System.Text.RegularExpressions;
using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

public class RegExpTests
{
    [Fact]
    public void MatchGlobalUnicodeNoMatchesReturnsNull()
    {
        var engine = new Engine();
        var result = engine.Evaluate("'abc'.match(/\\d/gu) === null").AsBoolean();

        result.Should().BeTrue();
    }

    [Fact]
    public void MatchGlobalUnicodeCollectsAllMatches()
    {
        var engine = new Engine();
        var result = engine.Evaluate("JSON.stringify('a1b22c333'.match(/\\d+/gu))").AsString();

        result.Should().Be("[\"1\",\"22\",\"333\"]");
    }

    [Fact]
    public void MatchGlobalUnicodeEmptyMatchesAdvanceByCodePoint()
    {
        var engine = new Engine();
        // 2 astral code points (4 UTF-16 units): empty matches at positions 0, 2, 4
        var result = engine.Evaluate("'\\u{1F600}\\u{1F600}'.match(/(?:)/gu).length").AsNumber();

        result.Should().Be(3);
    }

    [Theory]
    // A capturing group nested inside a quantified non-capturing group routes the pattern to
    // the custom (QuickJS-port) regex engine. Its greedy Char+/Range+ bulk-advance optimization
    // must not fire when the loop body has more than the single leading char/range atom,
    // otherwise trailing iterations get dropped (e.g. "abcabc" matched as "abca").
    [InlineData("(?:a(b)c)+", "abcabc", "[\"abcabc\",\"b\"]")]
    [InlineData("(?:a(b)c)+", "abc", "[\"abc\",\"b\"]")]
    [InlineData("(?:x(y)z)+", "xyzxyzxyz", "[\"xyzxyzxyz\",\"y\"]")]
    [InlineData("(?:a(b)c)+", "zzabcabc", "[\"abcabc\",\"b\"]")]
    [InlineData("(a(b)c)+", "abcabc", "[\"abcabc\",\"abc\",\"b\"]")]
    [InlineData("(?:(a)(b))+", "abab", "[\"abab\",\"a\",\"b\"]")]
    [InlineData("(?:([ab])(x))+", "axbx", "[\"axbx\",\"b\",\"x\"]")]
    // Range as the leading atom of a multi-atom body exercises the Range+ bulk-advance guard.
    [InlineData("(?:[a-c](x))+", "axbx", "[\"axbx\",\"x\"]")]
    // Single char/range body: the bulk-advance optimization SHOULD still apply and stay correct.
    [InlineData("(a)+", "aaa", "[\"aaa\",\"a\"]")]
    [InlineData("([a-z])+", "abc", "[\"abc\",\"c\"]")]
    public void MatchesNestedCaptureInsideQuantifiedGroup(string pattern, string input, string expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($"JSON.stringify(/{pattern}/.exec({JsonString(input)}))").AsString();

        result.Should().Be(expected);
    }

    private static string JsonString(string s) => System.Text.Json.JsonSerializer.Serialize(s);

    [Theory]
    [InlineData("")]
    [InlineData("u")]
    [InlineData("v")]
    public void NestedCaptureMatchesRawAstralCharacter(string flags)
    {
        const string astral = "\uD842\uDFB7";
        var engine = new Engine();
        var result = engine.Evaluate($"JSON.stringify(/(?:{astral}(a))+/{flags}.exec('{astral}a'))").AsString();

        result.Should().Be($"[\"{astral}a\",\"a\"]");
    }

    // A greedy .* followed by a character or class takes the custom engine's bulk scan, which tries
    // the continuation at every position the continuation's first atom can match, rightmost first
    // (https://tc39.es/ecma262/#sec-runtime-semantics-repeatmatcher-abstract-operation). When the rest
    // of the pattern fails at one candidate, every earlier candidate must still be tried. The expected
    // values are what V8 returns, as [index, match, ...captures]; the u flag forces the custom engine.
    // https://github.com/sebastienros/jint/issues/4263
    [Theory]
    [InlineData(@"/^.*ab/u", @"""abac""", @"[0,""ab""]")]
    [InlineData(@"/^.*[a]b/u", @"""abac""", @"[0,""ab""]")]
    [InlineData(@"/^a.*ab/u", @"""aaabac""", @"[0,""aaab""]")]
    [InlineData(@"/^.*a(b)/u", @"""abac""", @"[0,""ab"",""b""]")]
    [InlineData(@"/.*ab/u", @"""abac""", @"[0,""ab""]")]
    // several later candidates fail before the right one
    [InlineData(@"/^.*ab/u", @"""abacadae""", @"[0,""ab""]")]
    [InlineData(@"/^.*ab/u", @"""aaaa""", "null")]
    // class continuations: a single range and a multi-range class
    [InlineData(@"/^.*[a-c]x/u", @"""axbycz""", @"[0,""ax""]")]
    [InlineData(@"/^.*[ace]x/u", @"""axcyez""", @"[0,""ax""]")]
    // a capture after the continuation is rebuilt on the earlier candidate
    [InlineData(@"/^x.*a(b+)c/u", @"""xabbcabd""", @"[0,""xabbc"",""bb""]")]
    // the rightmost candidate is still preferred when it succeeds
    [InlineData(@"/^.*ab/u", @"""abab""", @"[0,""abab""]")]
    [InlineData(@"/^.*a(b)/u", @"""abxab""", @"[0,""abxab"",""b""]")]
    // a nested bulk scan fails under the outer scan's rightmost candidate
    [InlineData(@"/^.*a.*b/u", @"""aXbaY""", @"[0,""aXb""]")]
    // . stops at a line terminator unless s is set, so the candidates past one differ
    [InlineData(@"/^.*ab/u", @"""abac\nab""", @"[0,""ab""]")]
    [InlineData(@"/^.*ab/su", @"""abac\nad""", @"[0,""ab""]")]
    [InlineData(@"/^.*ab/u", @"""ac\nab""", "null")]
    [InlineData(@"/^.*ab/su", @"""ac\nab""", @"[0,""ac\nab""]")]
    [InlineData(@"/^.*ab/u", @"""abac\u2028ab""", @"[0,""ab""]")]
    [InlineData(@"/^.*ab/u", @"""xx\u2029ab""", "null")]
    [InlineData(@"/^.*ab/mu", @"""ac\nabac""", @"[3,""ab""]")]
    [InlineData(@"/.*\n/u", @"""ab\ncd""", @"[0,""ab\n""]")]
    // u: . consumes a whole surrogate pair, so the scan never stops between its two halves
    [InlineData(@"/^.*ab/u", @"""ab\uD83D\uDE00ac""", @"[0,""ab""]")]
    [InlineData(@"/^.*\uDC00/u", @"""\uD800\uDC00""", "null")]
    [InlineData(@"/^.*[\uDC00-\uDFFF]/u", @"""\uD800\uDC00""", "null")]
    [InlineData(@"/^.*\uDC00/u", @"""\uDC00\uD800\uDC00""", @"[0,""\udc00""]")]
    [InlineData(@"/^.*[\uDC00-\uDFFF]/u", @"""\uDC00\uD800\uDC00""", @"[0,""\udc00""]")]
    [InlineData(@"/^.*\uDC00/su", @"""\uDC00\uD800\uDC00""", @"[0,""\udc00""]")]
    // a scan inside a lookahead: the lookahead's own frames must still unwind correctly
    [InlineData(@"/^(?=.*ab)/u", @"""abac""", @"[0,""""]")]
    [InlineData(@"/^(?!.*ab)/u", @"""abac""", "null")]
    // without u the quantified capture still routes these to the custom engine, and there . consumes
    // one code unit, so the scan may stop between the halves of a pair
    [InlineData(@"/^(?:(x)|y)*.*ab/", @"""abac""", @"[0,""ab"",null]")]
    [InlineData(@"/^(?:(x)|y)*.*\uDC00/", @"""\uD800\uDC00""", "[0,\"\uD800\uDC00\",null]")]
    [InlineData(@"/^(?:(x)|y)*.*[\uDC00-\uDFFF]/", @"""\uD800\uDC00x""", "[0,\"\uD800\uDC00\",null]")]
    public void GreedyDotStarRetriesEarlierContinuationCandidates(string regex, string input, string expected)
    {
        var engine = new Engine();
        ((JsRegExp) engine.Evaluate(regex)).UsesDotNetEngine.Should().BeFalse();

        var result = engine.Evaluate($"var m = {regex}.exec({input}); JSON.stringify(m && [m.index].concat(m))").AsString();

        result.Should().Be(expected);
    }

    [Fact]
    public void GreedyDotStarRetriesEarlierCandidatesFromStickyAndGlobalLastIndex()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var sticky = /.*ab/uy;
            sticky.lastIndex = 1;
            var m = sticky.exec("xabac");
            JSON.stringify([m.index, m[0], sticky.lastIndex, "abac\nabac".match(/.*ab/gu), "abac\nxyz\nabxab".match(/^.*ab/gmu)])
            """).AsString();

        result.Should().Be("""[1,"ab",3,["ab","ab"],["ab","abxab"]]""");
    }

    // Under u or v the input is a list of code points
    // (https://tc39.es/ecma262/#sec-regexpbuiltinexec), so a surrogate pair is one astral code point,
    // which a character or a BMP class never matches even where it holds both halves on their own; a
    // lone surrogate is a code point of its own. A greedy Char+ or single-range Range+ that ends the
    // pattern takes the custom engine's bulk advance over code units, and so does the first-character
    // scan of a pattern that starts with a single range. Neither may stop between, or start at, the two
    // halves of a pair. The expected values are what V8 returns, as [index, match, ...captures]; the u
    // flag forces the custom engine.
    [Theory]
    [InlineData(@"/\uD800+/u", @"""\uD800\uD800\uDC00""", @"[0,""\ud800""]")]
    [InlineData(@"/x\uD800+/u", @"""x\uD800\uD800\uDC00""", @"[0,""x\ud800""]")]
    [InlineData(@"/\uD800+/u", @"""\uD800\uDC00\uD800\uD800""", @"[2,""\ud800\ud800""]")]
    [InlineData(@"/[\uD800-\uDFFF]+/u", @"""\uDC00\uD800\uDC00""", @"[0,""\udc00""]")]
    [InlineData(@"/[\uD800-\uDFFF]+/v", @"""\uDC00\uD800\uDC00""", @"[0,""\udc00""]")]
    [InlineData(@"/[\uD800-\uDFFF]+/u", @"""\uDC00\uDBFF\uDFFF\uDC00""", @"[0,""\udc00""]")]
    [InlineData(@"/[\uD800-\uDFFF]+/u", @"""\uDBFF\uDBFF\uDFFF""", @"[0,""\udbff""]")]
    // a class of lead surrogates: a run of lone leads ends before the lead of a pair
    [InlineData(@"/[\uD800-\uDBFF]+/u", @"""\uD800\uDBFF\uDC00""", @"[0,""\ud800""]")]
    [InlineData(@"/[\uD800-\uDBFF]+/u", @"""\uD800\uD801\uD802\uDC00\uD803""", @"[0,""\ud800\ud801""]")]
    // a class of trail surrogates: the trail of a pair is neither matched nor a place to start
    [InlineData(@"/[\uDC00-\uDFFF]+/u", @"""\uDC00\uDC01\uD800\uDC00\uDC02""", @"[0,""\udc00\udc01""]")]
    [InlineData(@"/[\uDC00-\uDFFF]+/u", @"""\uD800\uDC00\uDC00\uDC01""", @"[2,""\udc00\udc01""]")]
    // a range spanning the surrogate block holds every lone surrogate, and still no pair
    [InlineData(@"/[\0-\uFFFE]+/u", @"""ab\uD83D\uDE00c""", @"[0,""ab""]")]
    [InlineData(@"/[\0-\uFFFE]+/u", @"""ab\uD83Dc""", @"[0,""ab\ud83dc""]")]
    [InlineData(@"/[\u0100-\uFFFE]/u", @"""\uD83D\uDE00""", "null")]
    [InlineData(@"/[\u0100-\uFFFE]+/u", @"""a\uD83D\uDE00\u0101\u0102""", "[3,\"\u0101\u0102\"]")]
    [InlineData(@"/[\u0100-\uFFFE]+/u", @"""a\uDE00\u0101\uD83D""", "[1,\"\\ude00\u0101\\ud83d\"]")]
    // an astral literal matches the pair whole, and never one of its halves
    [InlineData(@"/\u{1F600}+/u", @"""\u{1F600}\u{1F600}x""", "[0,\"\uD83D\uDE00\uD83D\uDE00\"]")]
    [InlineData(@"/\u{1F600}+/u", @"""\uD83D\u{1F600}\u{1F600}\uDE00""", "[1,\"\uD83D\uDE00\uD83D\uDE00\"]")]
    // a character or class with no surrogate in it is unaffected by the pairs around it
    [InlineData(@"/a+/u", @"""baaab""", @"[1,""aaa""]")]
    [InlineData(@"/[a-z]+/u", @"""12abc\u{1F600}d""", @"[2,""abc""]")]
    [InlineData(@"/\d+/u", @"""a\uD800123\uDC00""", @"[2,""123""]")]
    // without u the quantified capture still routes these to the custom engine, and there the input
    // is code units, so either half of a pair matches on its own
    [InlineData(@"/^(?:(x)|y)*\uD800+/", @"""\uD800\uD800\uDC00""", @"[0,""\ud800\ud800"",null]")]
    [InlineData(@"/^(?:(x)|y)*[\uD800-\uDFFF]+/", @"""\uDC00\uD800\uDC00""", "[0,\"\\udc00\uD800\uDC00\",null]")]
    [InlineData(@"/^(?:(x)|y)*[\0-\uFFFE]+/", @"""ab\uD83D\uDE00c""", "[0,\"ab\uD83D\uDE00c\",null]")]
    [InlineData(@"/[\u0100-\uFFFE](?:(x)|y)*/", @"""\uD83D\uDE00""", @"[0,""\ud83d"",null]")]
    [InlineData(@"/[\u0100-\uFFFE](?:(x)|y)*/", @"""a\uDE00""", @"[1,""\ude00"",null]")]
    public void UnicodeQuantifiedCharOrRangeNeverSplitsASurrogatePair(string regex, string input, string expected)
    {
        var engine = new Engine();
        ((JsRegExp) engine.Evaluate(regex)).UsesDotNetEngine.Should().BeFalse();

        var result = engine.Evaluate($"var m = {regex}.exec({input}); JSON.stringify(m && [m.index].concat(m))").AsString();

        result.Should().Be(expected);
    }

    [Fact]
    public void UnicodeQuantifiedCharOrRangeNeverSplitsASurrogatePairFromStickyAndGlobalLastIndex()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            function sticky(re, input) {
                var out = [];
                for (var i = 0; i < 4; i++) {
                    re.lastIndex = i;
                    var m = re.exec(input);
                    out.push([i, m && m.index, m && m[0], re.lastIndex]);
                }
                return out;
            }
            var global = /\uD800+/gu;
            global.lastIndex = 2;
            var m = global.exec("\uD800\uD800\uDC00\uD800");
            JSON.stringify([
                sticky(/\uD800+/uy, "\uD800\uD800\uDC00\uD800"),
                sticky(/[\uD800-\uDFFF]+/uy, "\uDC00\uD800\uDC00\uDC01"),
                "\uD800\uD800\uDC00\uD800".match(/\uD800+/gu),
                "ab\uD83D\uDE00cd".match(/[\0-\uFFFE]+/gu),
                "\uDC00\uD800\uDC00\uDC01".match(/[\uD800-\uDFFF]+/gu),
                "\uD83D\uDE00\u0100".match(/[\u0100-\uFFFE]/gu),
                [m.index, m[0], global.lastIndex]])
            """).AsString();

        result.Should().Be(
            """[[[0,0,"\ud800",1],[1,null,null,0],[2,null,null,0],[3,3,"\ud800",4]],"""
            + """[[0,0,"\udc00",1],[1,null,null,0],[2,null,null,0],[3,3,"\udc01",4]],"""
            + """["\ud800","\ud800"],["ab","cd"],["\udc00","\udc01"],["""
            + "\"\u0100\"],[3,\"\\ud800\",4]]");
    }

    [Theory]
    [InlineData("gy")]
    [InlineData("guy")]
    public void MatchStickyGlobalCollectsAllAdjacentMatches(string flags)
    {
        // without 'u' exercises the .NET sticky fast path, with 'u' the generic exec loop
        var engine = new Engine();
        var result = engine.Evaluate($"JSON.stringify(['aaa'.match(/a/{flags}), 'ababab'.match(/ab/{flags})])").AsString();

        result.Should().Be("[[\"a\",\"a\",\"a\"],[\"ab\",\"ab\",\"ab\"]]");
    }

    [Theory]
    [InlineData("gy")]
    [InlineData("guy")]
    public void MatchStickyGlobalStopsAtFirstGap(string flags)
    {
        // matches after the gap exist but are not adjacent, so sticky matching must not include them
        var engine = new Engine();
        var result = engine.Evaluate($"JSON.stringify(['aabaa'.match(/a/{flags}), 'baa'.match(/a/{flags})])").AsString();

        result.Should().Be("[[\"a\",\"a\"],null]");
    }

    [Theory]
    [InlineData("gy")]
    [InlineData("guy")]
    public void MatchStickyGlobalAdvancesOverEmptyMatches(string flags)
    {
        var engine = new Engine();
        var result = engine.Evaluate($"JSON.stringify('aab'.match(/a*/{flags}))").AsString();

        result.Should().Be("[\"aa\",\"\",\"\"]");
    }

    [Fact]
    public void MatchStickyGlobalResetsLastIndex()
    {
        var engine = new Engine();
        var result = engine.Evaluate("var r = /a/gy; r.lastIndex = 2; JSON.stringify(['aaa'.match(r), r.lastIndex])").AsString();

        result.Should().Be("[[\"a\",\"a\",\"a\"],0]");
    }

    [Theory]
    [InlineData("")]
    [InlineData("u")]
    public void SplitCollectsSegmentsCapturesAndTail(string flags)
    {
        // without flags exercises the .NET fast path, with 'u' the generic exec loop
        var engine = new Engine();
        var result = engine.Evaluate($"JSON.stringify('a1b22c'.split(/(\\d+)/{flags}))").AsString();

        result.Should().Be("[\"a\",\"1\",\"b\",\"22\",\"c\"]");
    }

    [Theory]
    [InlineData("")]
    [InlineData("u")]
    public void SplitHonorsLimit(string flags)
    {
        var engine = new Engine();
        var result = engine.Evaluate($"JSON.stringify(['a,b,c'.split(/,/{flags}, 2), 'a1b2c'.split(/(\\d)/{flags}, 2)])").AsString();

        result.Should().Be("[[\"a\",\"b\"],[\"a\",\"1\"]]");
    }

    [Theory]
    [InlineData("")]
    [InlineData("u")]
    public void SplitKeepsEmptyLeadingAndTrailingSegments(string flags)
    {
        var engine = new Engine();
        var result = engine.Evaluate($"JSON.stringify([',a,'.split(/,/{flags}), ''.split(/x/{flags}), ''.split(/(?:)/{flags})])").AsString();

        result.Should().Be("[[\"\",\"a\",\"\"],[\"\"],[]]");
    }

    private const string TestRegex = "^(https?:\\/\\/)?([\\da-z\\.-]+)\\.([a-z\\.]{2,6})([\\/\\w\\.-]*)*\\/?$";
    private const string TestedValue = "https://archiverbx.blob.core.windows.net/static/C:/Users/USR/Documents/Projects/PROJ/static/images/full/1234567890.jpg";

    [Fact]
    public void CanNotBreakEngineWithLongRunningMatch()
    {
        var engine = new Engine(e => e.RegexTimeoutInterval(TimeSpan.FromSeconds(1)));

        Invoking(() =>
        {
            engine.Execute($"'{TestedValue}'.match(/{TestRegex}/)");
        }).Should().ThrowExactly<RegexMatchTimeoutException>();
    }

    [Fact]
    public void CanNotBreakEngineWithLongRunningRegExp()
    {
        var engine = new Engine(e => e.RegexTimeoutInterval(TimeSpan.FromSeconds(1)));

        Invoking(() =>
        {
            engine.Execute($"'{TestedValue}'.match(new RegExp(/{TestRegex}/))");
        }).Should().ThrowExactly<RegexMatchTimeoutException>();
    }

    [Fact]
    public void PreventsInfiniteLoop()
    {
        var engine = new Engine();
        var result = (JsArray) engine.Evaluate("'x'.match(/|/g);");
        result.Length.Should().Be((uint) 2);
        result[0].Should().Be("");
        result[1].Should().Be("");
    }

    [Fact]
    public void ToStringWithNonRegExpInstanceAndMissingProperties()
    {
        var engine = new Engine();
        var result = engine.Evaluate("/./['toString'].call({})").AsString();

        result.Should().Be("/undefined/undefined");
    }

    [Fact]
    public void ToStringWithNonRegExpInstanceAndValidProperties()
    {
        var engine = new Engine();
        var result = engine.Evaluate("/./['toString'].call({ source: 'a', flags: 'b' })").AsString();

        result.Should().Be("/a/b");
    }

    [Fact]
    public void MatchAllIteratorReturnsCorrectNumberOfElements()
    {
        var engine = new Engine();
        var result = engine.Evaluate("[...'one two three'.matchAll(/t/g)].length").AsInteger();

        result.Should().Be(2);
    }

    [Fact]
    public void ToStringWithRealRegExpInstance()
    {
        var engine = new Engine();
        var result = engine.Evaluate("/./['toString'].call(/test/g)").AsString();

        result.Should().Be("/test/g");
    }

    [Fact]
    public void ToStringPreserversOriginalPatternOfLiteral()
    {
        var engine = new Engine();
        var result = engine.Evaluate("/^x\\/\\\\r\\n\\u2028\\u2029\\0\0|[x/\\\\r\\n\\u2028\\u2029\\0\0]$/");

        var jsRegExp = result.Should().BeOfType<JsRegExp>().Which;
        jsRegExp.Source.Should().Be("^x\\/\\\\r\\n\\u2028\\u2029\\0\0|[x/\\\\r\\n\\u2028\\u2029\\0\0]$");
        jsRegExp.ToString().Should().Be("/^x\\/\\\\r\\n\\u2028\\u2029\\0\0|[x/\\\\r\\n\\u2028\\u2029\\0\0]$/");
    }

    [Fact]
    public void ToStringCorrectlyEscapesProblematicCharacters()
    {
        var engine = new Engine();
        var result = engine.Evaluate(@"new RegExp('^x/\\\r\n\u2028\u2029\\0\0|[x/\\\r\n\u2028\u2029\\0\0]$')");

        var jsRegExp = result.Should().BeOfType<JsRegExp>().Which;
        jsRegExp.Source.Should().Be("^x\\/\\r\\n\\u2028\\u2029\\0\0|[x/\\r\\n\\u2028\\u2029\\0\0]$");
        jsRegExp.ToString().Should().Be("/^x\\/\\r\\n\\u2028\\u2029\\0\0|[x/\\r\\n\\u2028\\u2029\\0\0]$/");
    }

    [Fact]
    public void ShouldNotThrowErrorOnIncompatibleRegex()
    {
        var engine = new Engine();
        engine.Evaluate(@"/[^]*?(:[rp][el]a[\w-]+)[^]*/").Should().NotBeNull();
        engine.Evaluate("/[^]a/").Should().NotBeNull();
        engine.Evaluate("new RegExp('[^]a')").Should().NotBeNull();

        engine.Evaluate("/[]/").Should().NotBeNull();
        engine.Evaluate("new RegExp('[]')").Should().NotBeNull();
    }

    [Fact]
    public void ShouldNotThrowErrorOnRegExNumericNegation()
    {
        var engine = new Engine();
        ReferenceEquals(JsNumber.DoubleNaN, engine.Evaluate("-/[]/")).Should().BeTrue();
    }

    [Fact]
    public void ShouldProduceCorrectSourceForSlashEscapes()
    {
        var engine = new Engine();
        var source = engine.Evaluate(@"/\/\//.source");
        source.Should().Be("\\/\\/");
    }

    [Theory]
    [InlineData("", "/()/ug", new[] { "" }, new[] { 0 })]
    [InlineData("💩", "/()/ug", new[] { "", "" }, new[] { 0, 2 })]
    [InlineData("ᴜⁿᵢ𝒸ₒᵈₑ is a 💩", "/i?/ug",
        new[] { "", "", "", "", "", "", "", "", "i", "", "", "", "", "", "" },
        new[] { 0, 1, 2, 3, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 16 })]
    public void ShouldNotMatchEmptyStringsWithinSurrogatePairsInUnicodeMode(string input, string pattern, string[] expectedCaptures, int[] expectedIndices)
    {
        var engine = new Engine();
        var matches = engine.Evaluate($"[...'{input}'.matchAll({pattern})]").AsArray();
        matches.Length.Should().Be((uint) expectedCaptures.Length);
        matches.Select((m, i) => m.Get(0).AsString()).Should().Equal(expectedCaptures);
        matches.Select(m => m.Get("index").AsInteger()).Should().Equal(expectedIndices);
    }

    [Fact]
    public void ShouldAllowProblematicGroupNames()
    {
        var engine = new Engine();

        var match = engine.Evaluate("'abc'.match(/(?<$group>b)/)").AsArray();
        var groups = match.Get("groups").AsObject();
        groups.GetOwnPropertyKeys().Select(k => k.AsString()).Should().Equal(["$group"]);
        groups["$group"].Should().Be("b");

        var result = engine.Evaluate("'abc'.replace(/(?<$group>b)/g, '-$<$group>-')").AsString();
        result.Should().Be("a-b-c");
    }

    [Fact]
    public void ShouldSupportRegExpModifiersInLiteralsAndConstructor()
    {
        var engine = new Engine();

        var prepared = Engine.PrepareScript("""
            const literal = /(?m-i:^a$)/i;
            `${literal.test('A\n')},${literal.test('a\n')}`;
            """);

        engine.Evaluate(prepared).AsString().Should().Be("false,true");
        engine.Evaluate("""
            const regex = new RegExp("(?m-i:^a$)", "i");
            `${regex.test('A\n')},${regex.test('a\n')}`;
            """).AsString().Should().Be("false,true");
    }

    [Fact]
    public void ShouldAllowClassSetSyntaxCharacterOutsideClassSetForFlagV()
    {
        var engine = new Engine();
        var result = engine.Evaluate(@"new RegExp('/-', 'v').test('/-')");
        result.AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void ShouldAllowClassSetReservedDoublePunctuatorCharactersOutsideClassSetForFlagV()
    {
        var engine = new Engine();
        var result = engine.Evaluate(@"new RegExp('&&!!##%%,,::;;<<==>>@@``~~', 'v').test('&&!!##%%,,::;;<<==>>@@``~~')");
        result.AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void ShouldAllowEscapedClassSetReservedPunctuatorsForFlagV()
    {
        var engine = new Engine();
        var result = engine.Evaluate(@"new RegExp('[\\!\\#\\%\\&\\,\\-\\:\\;\\<\\=\\>\\@\\`\\~]{14}', 'v').test('!#%&,-:;<=>@`~')");
        result.AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void Issue506()
    {
        var engine = new Engine();
        var result = engine.Evaluate("/[^]?(:[rp][el]a[\\w-]+)[^]/.test(':reagent-')").AsBoolean();
        result.Should().BeTrue();
    }

    // Engine routing tests for RegExpConstructor.NeedCustomEngine: .NET Regex is preferred
    // for performance whenever it can reproduce ECMAScript semantics, the custom
    // (QuickJS-port) engine is the fallback. A quantified group needs the custom engine when
    // its body contains a capturing group or lookaround assertion, or when its body can match
    // the empty string. The empty-body case diverges two ways: for a capturing body .NET
    // retains captures from earlier iterations and records empty-iteration captures, whereas
    // ECMAScript clears captures per iteration and rejects empty iterations; for a
    // non-capturing body .NET's empty-subexpression loop protection stops the repetition at
    // the first empty/zero-width alternative, whereas ECMAScript's RepeatMatcher prunes the
    // empty iteration and backtracks into a later consuming alternative (so the match itself
    // diverges). Nullable non-capturing bodies are routed conservatively — some, like a single
    // greedy-nullable alternative, would in fact agree with .NET
    // (https://tc39.es/ecma262/#sec-runtime-semantics-repeatmatcher-abstract-operation).

    [Theory]
    // string-tagcloud.js parseJSON patterns (hot in benchmarks)
    [InlineData(@"""[^""\\\n\r]*""|true|false|null|-?\d+(?:\.\d*)?(:?[eE][+\-]?\d+)?", "g")]
    [InlineData(@"(?:^|:|,)(?:\s*\[)+", "g")]
    // string-unpack-code.js pattern
    [InlineData(@"\b\w+\b", "g")]
    // quantified non-capturing groups without captures/lookarounds whose body cannot match
    // the empty string are .NET-safe
    [InlineData(@"(?:ab)+", "")]
    // quantified capturing groups whose body cannot match the empty string are .NET-safe
    [InlineData(@"(a+)+", "")]
    [InlineData(@"((?:a|b)c)*", "")]
    [InlineData(@"(:?[eE][+\-]?\d+)?", "")]
    public void UsesDotNetRegexWhenPatternIsTranslatable(string pattern, string flags)
    {
        var engine = new Engine();
        var regExp = (JsRegExp) engine.Realm.Intrinsics.RegExp.Construct([pattern, flags]);

        regExp.UsesDotNetEngine.Should().BeTrue();
    }

    [Theory]
    // capturing group inside a quantified group: .NET retains captures across iterations
    [InlineData(@"((a)|b)+", "")]
    [InlineData(@"(?:(a)|b)+", "")]
    // quantified capturing group whose body can match the empty string: .NET records empty captures
    [InlineData(@"(a*)*", "")]
    [InlineData(@"(a|)*", "")]
    [InlineData(@"(\b)*", "")]
    [InlineData(@"(a{0,2})+", "")]
    [InlineData(@"((?:a*))*", "")]
    // quantified non-capturing group whose body can match the empty string: .NET's empty-loop
    // protection stops at the first empty/zero-width alternative, ECMAScript backtracks into a
    // later consuming alternative (the match itself diverges)
    [InlineData(@"(?:|a)*", "")]
    [InlineData(@"(?:a*|b)*", "")]
    [InlineData(@"(?:a||b)*", "")]
    [InlineData(@"(?:^|a)+", "")]
    [InlineData(@"(?:a??)*", "")]
    // conservatively routed to custom as well (nullable non-capturing body, though .NET agrees here)
    [InlineData(@"(?:a*)+", "")]
    [InlineData(@"(?:a|)+b", "")]
    // quantified lookaround assertions
    [InlineData(@"(?=(a))+", "")]
    [InlineData(@"(?:(?=a).)+", "")]
    // forward backreference
    [InlineData(@"\1(a)", "")]
    // unicode modes and case-insensitive matching of non-ASCII content
    [InlineData("a", "u")]
    [InlineData("a", "v")]
    [InlineData("ä", "i")]
    public void UsesCustomEngineWhenDotNetSemanticsDiverge(string pattern, string flags)
    {
        var engine = new Engine();
        var regExp = (JsRegExp) engine.Realm.Intrinsics.RegExp.Construct([pattern, flags]);

        regExp.UsesDotNetEngine.Should().BeFalse();
    }

    [Fact]
    public void QuantifiedGroupCapturesAreClearedOnEachIteration()
    {
        var engine = new Engine();

        // the last iteration matches 'b', so the inner capture must be undefined
        engine.Evaluate("JSON.stringify(/((a)|b)+/.exec('ab'))").AsString().Should().Be("[\"ab\",\"b\",null]");
        engine.Evaluate("JSON.stringify(/(?:(a)|b)+/.exec('ab'))").AsString().Should().Be("[\"ab\",null]");
    }

    [Fact]
    public void QuantifiedCapturingGroupRejectsEmptyIterations()
    {
        var engine = new Engine();

        // an iteration matching the empty string fails per RepeatMatcher, so the capture
        // never participates and must not report an empty string
        engine.Evaluate("JSON.stringify(/(a*)*/.exec('b'))").AsString().Should().Be("[\"\",null]");
        engine.Evaluate("JSON.stringify(/(a*)*/.exec('ab'))").AsString().Should().Be("[\"a\",\"a\"]");
        engine.Evaluate("JSON.stringify(/(a|)*/.exec('b'))").AsString().Should().Be("[\"\",null]");
        engine.Evaluate("JSON.stringify(/(\\b)*/.exec('a'))").AsString().Should().Be("[\"\",null]");
    }

    [Fact]
    public void QuantifiedNonCapturingGroupWithNullableBodyMatchesPerSpec()
    {
        // Regression: a non-capturing quantified group whose body can reach the empty string
        // before a consuming alternative must not be delegated to .NET Regex, whose empty-loop
        // protection truncates the match. ECMAScript's RepeatMatcher prunes the empty iteration
        // and backtracks into the later consuming alternative, matching fully.
        var engine = new Engine();

        engine.Evaluate("/(?:a*|b)*/.exec('aaabbb')[0]").AsString().Should().Be("aaabbb");
        engine.Evaluate("/(?:|a)*/.exec('aaa')[0]").AsString().Should().Be("aaa");
        engine.Evaluate("/(?:a||b)*/.exec('aabb')[0]").AsString().Should().Be("aabb");
        engine.Evaluate("/(?:^|a)+/m.exec('abc')[0]").AsString().Should().Be("a");
        engine.Evaluate("/(?:a??)*/.exec('aaa')[0]").AsString().Should().Be("aaa");
        engine.Evaluate("/(?:\\b|a)*/.exec('aaa')[0]").AsString().Should().Be("aaa");
        engine.Evaluate("'aaa'.replace(/(?:|a)*/g, 'X')").AsString().Should().Be("XX");
    }

    [Theory]
    // without 'u' these route to .NET Regex, with 'u' to the custom engine; results must agree
    [InlineData("")]
    [InlineData("u")]
    public void QuantifiedNonCapturingGroupBehavesTheSameOnBothEngines(string flags)
    {
        var engine = new Engine();

        engine.Evaluate($"JSON.stringify('a:  [[x,  [y'.match(/(?:^|:|,)(?:\\s*\\[)+/g{flags}))").AsString().Should().Be("[\":  [[\",\",  [\"]");
        engine.Evaluate($"JSON.stringify('12.5e3 7 2E-3'.match(/-?\\d+(?:\\.\\d*)?(:?[eE][+\\-]?\\d+)?/g{flags}))").AsString().Should().Be("[\"12.5e3\",\"7\",\"2E-3\"]");
        engine.Evaluate($"JSON.stringify('aabxa'.match(/(?:a|)+/g{flags}).filter(function (s) {{ return s !== ''; }}))").AsString().Should().Be("[\"aa\",\"a\"]");
    }

    [Fact]
    public void TagCloudJsonValidationPipelineWorks()
    {
        // the json2.js-style parseJSON validation from the string-tagcloud benchmark;
        // both hot patterns route to .NET Regex and must produce spec-identical results
        var engine = new Engine();
        var result = engine.Evaluate("""
            var text = '[{"tag":"x","popularity":123},{"tag":"y","popularity":-1.5e+3,"ok":true,"nil":null}]';
            /^[\],:{}\s]*$/.test(text.replace(/\\./g, '@').
                replace(/"[^"\\\n\r]*"|true|false|null|-?\d+(?:\.\d*)?(:?[eE][+\-]?\d+)?/g, ']').
                replace(/(?:^|:|,)(?:\s*\[)+/g, ''))
            """).AsBoolean();

        result.Should().BeTrue();
    }

    // Regression tests for https://github.com/sebastienros/jint/issues/2454
    //
    // The TestRegex pattern triggers Jint's custom (QuickJS-port) regex engine via
    // RegExpConstructor.NeedCustomEngine — that engine has no built-in match timeout
    // (unlike .NET Regex which embeds MatchTimeout), so each prototype method must
    // honor the prepare-time RegexTimeout when calling the custom engine.

    [Theory]
    // RegExp.prototype[@@match] without /g → slow path (RegExpExec → CustomEngineBuiltinExec).
    [InlineData("'{0}'.match(/{1}/)")]
    // RegExp.prototype[@@match] with /g → custom-engine fast loop in Match().
    [InlineData("'{0}'.match(/{1}/g)")]
    // RegExp.prototype[@@replace] with /g → custom-engine fast loop in Replace().
    [InlineData("'{0}'.replace(/{1}/g, 'X')")]
    // RegExp.prototype.test() → custom-engine IsMatch fast path.
    [InlineData("/{1}/.test('{0}')")]
    // RegExp.prototype[@@search] → custom-engine Execute fast path.
    [InlineData("'{0}'.search(/{1}/)")]
    public void PreparedScriptHonorsRegexTimeoutForCustomEngine(string scriptTemplate)
    {
        var script = scriptTemplate.Replace("{0}", TestedValue).Replace("{1}", TestRegex);
        AssertPrepareTimeRegexTimeoutFires(script);
    }

    /// <summary>
    /// The dynamic sibling of <see cref="PreparedScriptHonorsRegexTimeoutForCustomEngine"/>: a pattern the
    /// custom engine has to take over, built by the script rather than written as a literal, runs under the
    /// same budget its literal form does. Before sebastienros/jint#3431 the two halves of one prepared
    /// script disagreed — the literal ran under the prepared script's timeout while <c>new RegExp(...)</c>
    /// was compiled under the parser package's default and matched under whatever the engine's constraint
    /// happened to be.
    /// </summary>
    [Fact]
    public void PreparedScriptHonorsRegexTimeoutForRuntimeBuiltCustomEngineRegex()
    {
        // The pattern is spelled as a JavaScript string literal here rather than a regex literal, so its
        // backslashes have to survive one more level of escaping.
        var patternAsJsString = TestRegex.Replace("\\", "\\\\");

        AssertPrepareTimeRegexTimeoutFires($"'{TestedValue}'.match(new RegExp('{patternAsJsString}'))");
    }

    [Fact]
    public void PreparedModuleHonorsRegexTimeoutForCustomEngine()
    {
        var preparationOptions = ModulePreparationOptions.Default with
        {
            ParsingOptions = ModulePreparationOptions.Default.ParsingOptions with
            {
                RegexTimeout = PrepareTimeRegexTimeout,
            },
        };

        var preparedModule = Engine.PrepareModule(
            $"export default '{TestedValue}'.match(/{TestRegex}/)",
            options: preparationOptions);

        // Engine is set to a long timeout so a regression that drops the prepare-time timeout on the floor
        // falls through to EngineRegexTimeout rather than to the modest default — see
        // ShouldHaveRunUnderThePrepareTimeBudget for why that is the wrong answer this test discriminates
        // against, and why it no longer needs a clock to do it.
        var engine = new Engine(o => o.RegexTimeoutInterval(EngineRegexTimeout));
        engine.Modules.Add("__main__", x => x.AddModule(preparedModule));

        var timedOut = Invoking(() => engine.Modules.Import("__main__"))
            .Should().ThrowExactly<RegexMatchTimeoutException>().Which;

        ShouldHaveRunUnderThePrepareTimeBudget(timedOut);
    }

    /// <summary>
    /// The budget the match that failed was actually running under — <b>not</b> a restatement of the
    /// configuration.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>RegExpPrototype.ExecuteWithTimeout</c> resolves the effective timeout into one local
    /// (<c>GetCustomEngineTimeout</c>: the prepared script's, falling back to the engine's), hands that local
    /// to the interpreter as its deadline, and constructs the <see cref="RegexMatchTimeoutException"/> from
    /// the very same local. So <see cref="RegexMatchTimeoutException.MatchTimeout"/> is a witness of which of
    /// the two budgets fired, thrown by the matcher that fired it — a regression that drops the prepare-time
    /// timeout reports <see cref="EngineRegexTimeout"/> here and fails, and there is no way to report
    /// <see cref="PrepareTimeRegexTimeout"/> while having actually waited out the other one.
    /// </para>
    /// <para>
    /// This replaces a wall-clock bound (#3379). That bound asked the same question — did this fire on one
    /// second or on thirty? — through a proxy, and the proxy does not survive a loaded runner: .NET and
    /// Jint's interpreter both check a regex deadline every <i>N</i> steps rather than continuously, so the
    /// overshoot scales with the machine and a one-second budget was measured reporting at 16.7 s against a
    /// 15 s bound on a contended Windows leg. Expressing the bound as a ratio of the thirty seconds would not
    /// have helped either, because the wrong answer's overshoot scales by the same factor — both candidates
    /// move together, so no fixed fraction separates them. The exception's own field does, exactly, and
    /// without measuring anything.
    /// </para>
    /// <para>
    /// It is also strictly narrower than the type check it accompanies:
    /// <c>RegExpInterpreter</c> raises the same exception type for a backtracking stack overflow, which
    /// carries no match timeout at all and used to satisfy <c>ThrowExactly</c>.
    /// </para>
    /// </remarks>
    private static void ShouldHaveRunUnderThePrepareTimeBudget(RegexMatchTimeoutException timedOut)
        => timedOut.MatchTimeout.Should().Be(
            PrepareTimeRegexTimeout,
            "the match must have run under the prepared script's own regex timeout rather than falling through to the engine's {0}",
            EngineRegexTimeout);

    /// <summary>
    /// The wrong answer. Deliberately far from <see cref="PrepareTimeRegexTimeout"/> so that a regression is
    /// unmistakable in the witness above, and finite so that a regression which dropped <em>both</em> budgets
    /// is reported rather than hanging the run.
    /// </summary>
    private static readonly TimeSpan EngineRegexTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan PrepareTimeRegexTimeout = TimeSpan.FromSeconds(1);

    private static void AssertPrepareTimeRegexTimeoutFires(string script)
    {
        var preparationOptions = ScriptPreparationOptions.Default with
        {
            ParsingOptions = ScriptPreparationOptions.Default.ParsingOptions with
            {
                RegexTimeout = PrepareTimeRegexTimeout,
            },
        };

        var preparedScript = Engine.PrepareScript(script, options: preparationOptions);

        // Engine is set to a long timeout so a regression that drops the prepare-time timeout on the floor
        // falls through to EngineRegexTimeout rather than to the modest default — see
        // ShouldHaveRunUnderThePrepareTimeBudget.
        var engine = new Engine(o => o.RegexTimeoutInterval(EngineRegexTimeout));

        var timedOut = Invoking(() => engine.Execute(preparedScript))
            .Should().ThrowExactly<RegexMatchTimeoutException>().Which;

        ShouldHaveRunUnderThePrepareTimeBudget(timedOut);
    }

    // ---- host-supplied .NET Regex (RegExpConstructor.Construct(Regex, ...)) ----

    [Fact]
    public void HostSuppliedRegexSupportsPrototypeMethods()
    {
        // A Regex handed over by the host carries no Acornima parse result, so every lane keyed on it
        // has to fall back to the .NET engine rather than dereferencing an absent custom engine.
        var engine = new Engine();
        engine.SetValue("re", new Regex("[a-z]+"));

        engine.Evaluate("re.test('abc')").AsBoolean().Should().BeTrue();
        engine.Evaluate("re.test('123')").AsBoolean().Should().BeFalse();
        engine.Evaluate("JSON.stringify(re.exec('12ab34'))").AsString().Should().Be("""["ab"]""");
        engine.Evaluate("'12ab34'.search(re)").AsNumber().Should().Be(2);
        engine.Evaluate("JSON.stringify('12ab34'.match(re))").AsString().Should().Be("""["ab"]""");
        engine.Evaluate("'12ab34'.replace(re, 'X')").AsString().Should().Be("12X34");

        // split is the one operation out of reach: @@split rebuilds a sticky splitter from `source`,
        // which for a host Regex is deliberately an invalid JS pattern ("?[native regex]").
        Invoking(() => engine.Evaluate("'1a2b3'.split(re)")).Should().Throw<JavaScriptException>();
    }

    [Fact]
    public void HostSuppliedRegexReportsCaptureGroups()
    {
        var engine = new Engine();
        engine.SetValue("re", new Regex("([a-z])(b)"));
        engine.SetValue("named", new Regex("(?<first>[a-z])b"));

        engine.Evaluate("JSON.stringify(Array.from(re.exec('xab')))").AsString().Should().Be("""["ab","a","b"]""");
        engine.Evaluate("'xab'.replace(re, '[$1|$2]')").AsString().Should().Be("x[a|b]");
        engine.Evaluate("named.exec('xab').groups.first").AsString().Should().Be("a");
    }

    // ---- RegExp.prototype.test lastIndex handling (https://tc39.es/ecma262/#sec-regexpbuiltinexec) ----

    [Theory]
    [InlineData("g")]
    [InlineData("y")]
    [InlineData("gu")]
    public void TestOnEmptySubjectWithLastIndexPastTheEnd(string flags)
    {
        // Step 15.a: lastIndex > length returns null after resetting lastIndex; the empty subject is
        // not special-cased.
        var engine = new Engine();
        var result = engine.Evaluate($"var re = /a/{flags}; re.lastIndex = 5; JSON.stringify([re.test(''), re.lastIndex])");

        result.AsString().Should().Be("[false,0]");
    }

    [Theory]
    [InlineData("g")]
    [InlineData("y")]
    public void TestMatchesZeroLengthAtEndOfSubject(string flags)
    {
        // lastIndex == length is a legal start position: only lastIndex > length fails outright.
        var engine = new Engine();
        var result = engine.Evaluate($"var re = /a*/{flags}; re.lastIndex = 3; JSON.stringify([re.test('abc'), re.lastIndex])");

        result.AsString().Should().Be("[true,3]");
    }

    [Theory]
    [InlineData("g")]
    [InlineData("y")]
    public void TestResetsLastIndexWhenItIsPastTheEnd(string flags)
    {
        // Step 15.a.i: a global/sticky regexp resets lastIndex before returning null, so the next
        // test() starts over instead of latching false.
        var engine = new Engine();
        var result = engine.Evaluate($"var re = /a/{flags}; re.lastIndex = 10; JSON.stringify([re.test('abc'), re.lastIndex, re.test('abc'), re.lastIndex])");

        result.AsString().Should().Be("[false,0,true,1]");
    }

    [Theory]
    [InlineData("")]
    [InlineData("i")]
    [InlineData("u")]
    public void TestLeavesLastIndexAloneOnNonGlobalNonStickyRegExp(string flags)
    {
        // Step 10 sets the *local* lastIndex to 0 for a non-global, non-sticky regexp; the property
        // itself is never written, so a non-writable lastIndex must not raise a TypeError.
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var re = /a/{{flags}};
            Object.defineProperty(re, 'lastIndex', { value: 5, writable: false });
            JSON.stringify([re.test('abc'), re.lastIndex])
            """);

        result.AsString().Should().Be("[true,5]");
    }
    // ---- RegExp.prototype[Symbol.replace] lastIndex handling
    // (https://tc39.es/ecma262/#sec-regexp.prototype-@@replace) ----

    [Theory]
    [InlineData("")]
    [InlineData("i")]
    [InlineData("u")]
    [InlineData("iu")]
    public void ReplaceLeavesLastIndexAloneOnNonGlobalRegExp(string flags)
    {
        // Only step 9 writes lastIndex, and only when the regexp is global. A non-global one is left
        // exactly as the script set it - including a -0 that a write of +0 would quietly normalize.
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var re = /a/{{flags}};
            re.lastIndex = -0;
            re[Symbol.replace]('a', 'b');
            var kept = /a/{{flags}};
            kept.lastIndex = 7;
            kept[Symbol.replace]('a', 'b');
            JSON.stringify([Object.is(re.lastIndex, -0), kept.lastIndex])
            """);

        result.AsString().Should().Be("[true,7]");
    }

    [Fact]
    public void ReplaceLeavesLastIndexWhereAReplacerFunctionPutIt()
    {
        // The exec loop of steps 11-12 runs to exhaustion before the first replacer call, so by then
        // lastIndex is back to +0 and nothing may overwrite what the replacer assigns afterwards.
        var engine = new Engine();
        var result = engine.Evaluate("""
            var re = /x/g;
            re.lastIndex = 3;
            var seen = [];
            '0x2x4x6x8'.replace(re, function () { seen.push(re.lastIndex++); return 'y'; });
            JSON.stringify([seen, re.lastIndex])
            """);

        result.AsString().Should().Be("[[0,1,2,3],4]");
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("y", true)]
    [InlineData("g", false)]
    [InlineData("gy", false)]
    public void ReplaceCoercesLastIndexOnNonGlobalRegExp(string flags, bool expectedCoercion)
    {
        // RegExpBuiltinExec step 2 coerces lastIndex whatever the flags say, and only a global regexp
        // has had that value replaced by the +0 of step 9 before the coercion could run.
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var re = new RegExp('a', '{{flags}}');
            var called = false;
            re.lastIndex = { valueOf: function () { called = true; return 0; } };
            re[Symbol.replace]('', '');
            called
            """);

        result.AsBoolean().Should().Be(expectedCoercion);
    }

    [Fact]
    public void ReplaceHonoursARecompileFromTheLastIndexCoercion()
    {
        // Step 2 runs before step 3 reads the flags and step 8 reads the matcher, so a compile() from
        // inside the coercion decides which pattern the very same exec goes on to match with.
        var engine = new Engine();
        var result = engine.Evaluate("""
            var re = new RegExp('a', '');
            re.lastIndex = { valueOf: function () { re.compile('b'); return 0; } };
            var replaced = re[Symbol.replace]('b', 'pass');

            var toGlobal = new RegExp('a', '');
            toGlobal.lastIndex = { valueOf: function () { toGlobal.compile('a', 'g'); return 0; } };
            toGlobal[Symbol.replace]('a', '');

            var fromSticky = new RegExp('a', 'y');
            fromSticky.lastIndex = { valueOf: function () { fromSticky.compile('a', ''); fromSticky.lastIndex = 9000; return 0; } };
            fromSticky[Symbol.replace]('a', '');

            JSON.stringify([replaced, toGlobal.lastIndex, fromSticky.lastIndex])
            """);

        result.AsString().Should().Be("""["pass",1,9000]""");
    }

    [Fact]
    public void ReplaceStartsAStickyRegExpAtItsLastIndex()
    {
        // A sticky match is anchored at lastIndex and writes the end position back. The non-ASCII
        // pattern is what routes this through the custom engine, whose fast path used to scan from
        // the start of the subject regardless.
        var engine = new Engine();
        var result = engine.Evaluate("""
            var re = /µ/iy;
            re.lastIndex = 1;
            JSON.stringify([re[Symbol.replace]('Xµ', 'Z'), re.lastIndex])
            """);

        result.AsString().Should().Be("""["XZ",2]""");
    }

    // ---- RegExp.prototype.exec replaced by an accessor (https://tc39.es/ecma262/#sec-regexpexec) ----

    [Fact]
    public void ReplacingExecWithAnAccessorDoesNotInvokeItOnThePrototype()
    {
        // Deciding whether exec is still the built-in must not perform an ordinary [[Get]]: that calls
        // a script-installed getter an extra time, with RegExp.prototype as the receiver rather than
        // the regexp being matched.
        var engine = new Engine();
        var result = engine.Evaluate("""
            var builtinExec = RegExp.prototype.exec;
            var receivers = [];
            Object.defineProperty(RegExp.prototype, 'exec', {
                configurable: true,
                get: function () { receivers.push(this); return builtinExec; }
            });
            var re = /a+/g;
            var matched = 'aabbaa'.match(re);
            Object.defineProperty(RegExp.prototype, 'exec', {
                value: builtinExec, writable: true, enumerable: false, configurable: true
            });
            JSON.stringify([matched, receivers.length, receivers.every(function (r) { return r === re; })])
            """);

        result.AsString().Should().Be("""[["aa","aa"],3,true]""");
    }

    // ---- Case-insensitive matching across the ASCII/non-ASCII boundary
    // (https://tc39.es/ecma262/#sec-runtime-semantics-canonicalize-ch) ----

    [Theory]
    // Canonicalize is toUpperCase in non-Unicode mode, so U+00B5 MICRO SIGN and U+039C GREEK CAPITAL
    // MU share a canonical value and match either way round.
    [InlineData(@"/\xB5/i", 0x039C, true)]
    [InlineData(@"/Μ/i", 0x00B5, true)]
    // The Latin-1 pair whose uppercase stays non-ASCII matches too.
    [InlineData(@"/\xFF/i", 0x0178, true)]
    // ... but step 9 keeps a character at or above U+0080 whose uppercase is ASCII to itself, so these
    // pairs stay distinct however alike .NET's IgnoreCase considers them.
    [InlineData(@"/\x6B/i", 0x212A, false)]
    [InlineData("/k/i", 0x212A, false)]
    [InlineData("/K/i", 0x212A, false)]
    [InlineData("/[a-z]/i", 0x212A, false)]
    [InlineData("/[j-l]/i", 0x212A, false)]
    // ... and the word-character set contains them, so it carries the same hazard.
    [InlineData(@"/\w/i", 0x212A, false)]
    [InlineData(@"/\x73/i", 0x017F, false)]
    [InlineData(@"/\xDF/i", 0x1E9E, false)]
    [InlineData(@"/\xE5/i", 0x212B, false)]
    public void CaseInsensitiveMatchingUsesCanonicalizeNotDotNetCaseFolding(string pattern, int subject, bool expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($"{pattern}.test(String.fromCharCode({subject}))");

        result.AsBoolean().Should().Be(expected);
    }

    [Theory]
    // In Unicode mode Canonicalize is Simple Case Folding, and the two non-ASCII characters that fold
    // into ASCII must be found even though the first-character scan searches for ASCII code units.
    [InlineData("/s/iu", 0x017F, 1)]
    [InlineData("/S/iu", 0x017F, 1)]
    [InlineData("/k/iu", 0x212A, 1)]
    [InlineData("/K/iu", 0x212A, 1)]
    [InlineData("/s+/iu", 0x017F, 2)]
    public void UnicodeCaseFoldingFindsTheNonAsciiFoldingPartners(string pattern, int subject, int repeat)
    {
        var engine = new Engine();
        var result = engine.Evaluate(
            $"{pattern}.exec(String.fromCharCode({subject}).repeat({repeat}))[0].length");

        result.AsNumber().Should().Be(repeat);
    }

    [Fact]
    public void UnicodeCaseFoldingFindsAFoldingPartnerInsideALiteralPrefix()
    {
        // The multi-code-unit scan path searches for the whole literal with OrdinalIgnoreCase, which
        // knows nothing about the folding partners either.
        var engine = new Engine();
        var result = engine.Evaluate("""
            JSON.stringify([/as/iu.exec('xxaſ')[0], /sa/iu.exec('xxſa')[0]])
            """);

        result.AsString().Should().Be("[\"aſ\",\"ſa\"]");
    }
    [Theory]
    // The word-boundary assertions classify their neighbours with .NET's own word-character set,
    // which takes in U+0130 LATIN CAPITAL LETTER I WITH DOT ABOVE. The spec's WordCharacters
    // doesn't have it in non-Unicode mode, so U+0130 is a boundary on both sides.
    [InlineData(@"/a\b/", "aİ", true)]
    [InlineData(@"/a\B/", "aİ", false)]
    [InlineData(@"/\bk/", "İk", true)]
    [InlineData(@"/\Bk/", "İk", false)]
    [InlineData(@"/a\b/i", "aİ", true)]
    [InlineData(@"/a\B/i", "aİ", false)]
    [InlineData(@"/\bk/i", "İk", true)]
    [InlineData(@"/\Bk/i", "İk", false)]
    public void WordBoundariesTreatTheDottedCapitalIAsANonWordCharacter(string pattern, string subject, bool expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($"{pattern}.test({ToJsLiteral(subject)})");

        result.AsBoolean().Should().Be(expected);
    }

    [Fact]
    public void EveryOperationTreatsTheDottedCapitalIAsANonWordCharacter()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const s = 'aİb ab';
            const boundary = /\bb/;
            JSON.stringify([
                /\b\w+\b/.exec(s),
                s.match(/\b\w+\b/g),
                [...s.matchAll(/\w+\b/g)].map(m => m[0]),
                s.replace(/\b\w/g, 'x'),
                s.replace(/\b\w/g, m => m.toUpperCase()),
                s.split(/\b/),
                s.search(/\bb/),
                s.search(/\B/),
                [boundary.test(s), boundary.test('ab'), boundary.test(s)]
            ])
            """);

        result.AsString().Should().Be(
            """[["a"],["a","b","ab"],["a","b","ab"],"xİx xb","AİB Ab",["a","İ","b"," ","ab"],2,5,[true,false,true]]""");
    }

    [Theory]
    // The parser writes the assertions as lookarounds, which .NET matches several times slower than its own.
    // This fails when a new version of the parser writes them in another way.
    [InlineData(@"\bfoo\b", "")]
    [InlineData(@"\bfoo\b", "i")]
    [InlineData(@"o\Bo|\Bf", "g")]
    [InlineData(@"o\Bo|\Bf", "gi")]
    public void WordBoundariesOfDotNetAreUsed(string pattern, string flags)
    {
        var engine = new Engine();

        var constructed = (JsRegExp) engine.Realm.Intrinsics.RegExp.Construct([pattern, flags]);
        constructed.Value.ToString().Should().Be(pattern);

        var prepared = (JsRegExp) engine.Evaluate(Engine.PrepareScript($"/{pattern}/{flags}"));
        prepared.Value.ToString().Should().Be(pattern);
        prepared.Value.Options.Should().HaveFlag(RegexOptions.Compiled);
    }

    [Fact]
    public void APatternWithAWordBoundaryKeepsItsGroups()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            const m = /(?<first>\b\w+\b) (\w+)(x)?/.exec('foo bar');
            JSON.stringify([m, m.groups.first])
            """);

        result.AsString().Should().Be("""[["foo bar","foo","bar",null],"foo"]""");
    }

    [Theory]
    // \W is the one construct the .NET adaptation expands into a positive class spanning the whole
    // BMP while excluding the ASCII word characters. Closing that class under IgnoreCase pulls the
    // partners of its non-ASCII members back in, so /\W/i matched 'k' on .NET 7+ and 'I' on .NET
    // Framework - a divergence a pure-ASCII subject already shows.
    [InlineData(@"/\W/i", "k", false)]
    [InlineData(@"/\W/i", "K", false)]
    [InlineData(@"/\W/i", "i", false)]
    [InlineData(@"/\W/i", "I", false)]
    [InlineData(@"/[\W]/i", "k", false)]
    [InlineData(@"/\W/i", "-", true)]
    public void NegatedWordClassDoesNotTakeInItsMembersCasePartners(string pattern, string subject, bool expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($"{pattern}.test({ToJsLiteral(subject)})");

        result.AsBoolean().Should().Be(expected);
    }

    [Fact]
    public void OneRegExpAlternatesBetweenEnginesAcrossSubjects()
    {
        // The engine is chosen per subject, so the same instance has to answer correctly whichever
        // subject it sees next - including after a compile() drops what it had determined.
        var engine = new Engine();
        var result = engine.Evaluate("""
            var kelvin = String.fromCharCode(0x212A);
            var re = /[a-z]/i;
            var answers = [re.test('Q'), re.test(kelvin), re.test('Q'), re.test(kelvin), re.test('4')];
            re.compile('[0-9]', 'i');
            answers.push(re.test(kelvin), re.test('4'), re.test('Q'));
            JSON.stringify(answers)
            """);

        result.AsString().Should().Be("[true,false,true,false,false,false,true,false]");
    }

    [Fact]
    public void GlobalMatchOverASubjectCarryingATriggerStaysCorrectForEveryMatch()
    {
        // The per-subject probe is memoized by string instance so a match loop scans the subject once;
        // the memo must not let the first answer stand for a different subject.
        var engine = new Engine();
        var result = engine.Evaluate("""
            var kelvin = String.fromCharCode(0x212A);
            var re = /[a-z]+/gi;
            var withTrigger = 'ab' + kelvin + 'cd';
            var first = withTrigger.match(re);
            var second = 'abcd'.match(re);
            var third = withTrigger.match(re);
            JSON.stringify([first, second, third])
            """);

        result.AsString().Should().Be("""[["ab","cd"],["abcd"],["ab","cd"]]""");
    }

    [Theory]
    // Routing pin. A case-insensitive pattern that merely mentions 'k', covers it with a range, or
    // uses \w keeps the .NET engine and is diverted per subject; only the verdict that holds for
    // every subject takes a pattern away from it. Losing this would put the most common
    // case-insensitive patterns in real scripts on the bytecode interpreter for every match.
    [InlineData("[a-z0-9]+", "i", false)]
    [InlineData(@"\w+", "i", false)]
    [InlineData("k", "i", false)]
    [InlineData("check", "i", false)]
    [InlineData(@"\bfoo\b", "i", false)]
    [InlineData(@"\x6B", "i", false)]
    // ... while non-ASCII pattern content and \W do, on every subject.
    [InlineData(@"\xB5", "i", true)]
    [InlineData(@"Μ", "i", true)]
    [InlineData(@"\W", "i", true)]
    [InlineData("[a-z]", "u", true)]
    public void CaseInsensitivePatternsKeepTheDotNetEngineUnlessTheyDivergeOnEverySubject(
        string pattern, string flags, bool needsCustomEngine)
    {
        Jint.Native.RegExp.RegExpConstructor.NeedCustomEngine(pattern, flags).Should().Be(needsCustomEngine);
    }

    private static string ToJsLiteral(string value)
    {
        var builder = new System.Text.StringBuilder(value.Length * 6 + 2);
        builder.Append('\'');
        foreach (var c in value)
        {
            builder.Append("\\u").Append(((int) c).ToString("x4", System.Globalization.CultureInfo.InvariantCulture));
        }

        return builder.Append('\'').ToString();
    }
}
