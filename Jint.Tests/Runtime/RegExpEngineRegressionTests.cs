#nullable enable

using System.Text.RegularExpressions;
using Jint.Native;

namespace Jint.Tests.Runtime;

/// <summary>
/// Pins the defects that moving every pattern onto the GregsEx ECMAScript matcher surfaced, in the matcher and in the
/// RegExp built-ins around it. Each case is one that answered wrongly, threw or ran pathologically slowly at some point
/// of the migration; see docs/design/regexp-gregsex-migration.md.
/// </summary>
public class RegExpEngineRegressionTests
{
    private static JsValue Evaluate(string source) => new Engine().Evaluate(source);

    // For a search that fills the backtracking storage. It takes a second, but a starved machine has taken it past the
    // default ten, and what these tests assert is the error, not the time.
    private static Engine CreateEngineForExhaustion() => new(static options => options.Constraints.RegexTimeout = TestBudgets.WedgeCeiling);

    // A lone surrogate written as an escape next to a raw one is two code points under u/v, never a pair: the literal
    // plans used to assemble them into one UTF-16 string and match U+1F438.
    [TestCase("new RegExp('\\\\uD83D\\uDC38', 'u').exec('\\u{1F438}')")]
    [TestCase("new RegExp('x\\\\uD83D\\uDC38', 'u').exec('x\\u{1F438}')")]
    [TestCase("new RegExp('\\\\uD83D\\uDC38|zz', 'u').exec('\\u{1F438}')")]
    // ... and a prefilter hit on the trail half of a pair is not a place a u/v match may start.
    [TestCase("/[\\uDC38]/u.exec('\\uD83D\\uDC38')")]
    [TestCase("/\\uDC38/u.exec('\\uD83D\\uDC38')")]
    public void LoneSurrogatesStayLoneUnderUnicodeModes(string script)
    {
        Evaluate(script).IsNull().Should().BeTrue();
    }

    [Test]
    public void QuantifierBoundsBeyondInt32AreAdmitted()
    {
        // Upstream GregsEx refuses these with ProgramLimitExceeded; ECMAScript admits any DecimalDigits.
        Evaluate("new RegExp('b{' + Number.MAX_SAFE_INTEGER + '}', 'u').test('')").AsBoolean().Should().BeFalse();
        Evaluate("new RegExp('b{1,' + Number.MAX_SAFE_INTEGER + '}').exec('bbb')[0]").AsString().Should().Be("bbb");
    }

    [Test]
    public void AnUnsatisfiableFixedLengthSequenceFailsInsteadOfThrowing()
    {
        // The atomic-sequence plan summed its step minimums in an int, wrapped negative and sliced past the subject.
        Evaluate("''.match(/.{2147483647}11/)").IsNull().Should().BeTrue();
        Evaluate("/x{2147483647,2147483648}x/.test('1')").AsBoolean().Should().BeFalse();
    }

    [Test]
    public void AReplacerSeesUndefinedForAGroupThatDidNotParticipate()
    {
        // RegExp.prototype[@@replace] step 14.k: an undefined capture is passed as undefined, not as "".
        Evaluate("var seen = []; 'x'.replace(/x(.)?/g, function (m, g) { seen.push(g === undefined); }); seen.join()")
            .AsString().Should().Be("true");
        Evaluate("var seen = []; 'x'.replace(/x(.)?/, function (m, g) { seen.push(g === undefined); }); seen.join()")
            .AsString().Should().Be("true");
        Evaluate("'ab'.replace(/(a)(c)?/, '[$1|$2]')").AsString().Should().Be("[a|]b");
    }

    [Test]
    public void AGreedyRunGivesCharactersBackOneAtATime()
    {
        // The counted greedy choice must offer every shorter length, longest first, exactly as one choice per
        // character did.
        Evaluate("/a.*a/.exec('xabcabcx')[0]").AsString().Should().Be("abca");
        Evaluate("/^(\\w*)(\\w)$/.exec('abc').slice(1).join()").AsString().Should().Be("ab,c");
        Evaluate("/(\\d{2,4})(\\d)/.exec('123456').slice(1).join()").AsString().Should().Be("1234,5");
        Evaluate("/.*\\uD83D\\uDE00/u.exec('a\\u{1F600}b\\u{1F600}c')[0]").AsString().Should().Be("a\U0001F600b\U0001F600");
        Evaluate("/x[\\s\\S]*?y/.exec('x1y2y')[0]").AsString().Should().Be("x1y");
    }

    [Test]
    public void ALongGreedyRunNeedsNoFrameGrowthToSucceed()
    {
        // A greedy .* over a subject far longer than the initial frame reservation.
        Evaluate("var s = 'a' + 'b'.repeat(200000) + 'a'; /a.*a/.exec(s)[0].length").AsNumber().Should().Be(200002);
        Evaluate("var s = 'b'.repeat(200000); s.split(/b*/).length").AsNumber().Should().Be(2);
    }

    [TestCase("/ZZQ/i.test('xxzZqxx')", true)]
    [TestCase("/[k]/i.test('\\u212A')", false)] // legacy Canonicalize keeps KELVIN SIGN apart from 'k'
    [TestCase("/[k]/iu.test('\\u212A')", true)] // Unicode case folding does not
    [TestCase("/\\u212A/iu.test('k')", true)]
    [TestCase("/s/i.test('\\u017F')", false)]
    [TestCase("/s/iu.test('\\u017F')", true)]
    [TestCase("/\\s*,\\s*x/.test('a ,  x')", true)]
    [TestCase("/(?=\\d)\\w+/.exec('ab12')[0] === '12'", true)]
    public void PrefiltersAdmitEveryCharacterThatCanStartAMatch(string script, bool expected)
    {
        Evaluate(script).AsBoolean().Should().Be(expected);
    }

    // The FIRST-strings prefilter searches OrdinalIgnoreCase, which agrees with Canonicalize only on ASCII and not on
    // k/s under u/v (KELVIN SIGN, LONG S): those must stay findable through the VM.
    [TestCase("/agggtaaa|tttaccct/i.exec('xxAgGgTaAaxx').index === 2", true)]
    [TestCase("'xCgggtaaaxTTTACCCgx'.match(/[cgt]gggtaaa|tttaccc[acg]/ig).join() === 'Cgggtaaa,TTTACCCg'", true)]
    [TestCase("'GGGTAAAc'.match(/[cgt]gggtaaa|tttaccc[acg]/ig) === null", true)]
    [TestCase("/kk/iu.test('\u212A\u212A')", true)]
    [TestCase("/ss/iu.test('\u017Fs')", true)]
    [TestCase("/kk/i.test('\u212A\u212A')", false)]
    [TestCase("/(?:ab|cd)\\b/i.exec('xx CD yy').index === 3", true)]
    public void StringPrefiltersFindEveryMatch(string script, bool expected)
    {
        Evaluate(script).AsBoolean().Should().Be(expected);
    }

    [Test]
    public void AUnicodeGreedyRunGivesBackWholeCodePoints()
    {
        Evaluate("/a.*a/u.exec('xa\\u{1F600}a\\u{1F600}b')[0]").AsString().Should().Be("a\U0001F600a");
        Evaluate("/q[^z]*\\u{1F600}/u.exec('q1\\u{1F600}2\\u{1F600}3')[0]").AsString().Should().Be("q1\U0001F6002\U0001F600");
        Evaluate("/.*\\uDE00/u.exec('a\\u{1F600}b')").IsNull().Should().BeTrue();
    }

    [Test]
    public void AReplacementWithNoMatchReturnsTheSubject()
    {
        Evaluate("var s = 'abc'.repeat(10); s.replace(/zz/g, 'x') === s").AsBoolean().Should().BeTrue();
    }

    // A nullable repeat now runs on the atomic-sequence plan: its run is taken whole only where nothing after it
    // could have used a shorter one.
    [TestCase("JSON.stringify('a , b,c ,d, e'.split(/\\s*,\\s*/))", """["a","b","c","d","e"]""")]
    [TestCase("'x  ,  y'.match(/\\s*,\\s*/)[0]", "  ,  ")]
    [TestCase("String('x y, z'.match(/\\s*,\\s*/).index)", "3")]
    [TestCase("String((function () { var re = /\\s*,/g; re.lastIndex = 2; return re.exec('a , b ,c').index; })())", "2")]
    [TestCase("String(/\\s*,\\s*/y.exec('a ,b'))", "null")]
    [TestCase("(function () { var re = /\\s*,\\s*/y; re.lastIndex = 1; return re.exec('a ,b')[0]; })()", " ,")]
    [TestCase("/[a-c]*d/.exec('xxabcabdz')[0]", "abcabd")]
    [TestCase("/x?y/.exec('aaxyz')[0]", "xy")]
    [TestCase("String(/^\\s*$/.test(' x '))", "false")]
    public void NullableRepeatsMatchAsTheyDidOnTheVm(string script, string expected)
    {
        Evaluate(script).AsString().Should().Be(expected);
    }

    // Under legacy i a class has a folded membership bitmap, and a literal no other character canonicalizes with is
    // planned as a plain literal; Canonicalize's ASCII and BMP rules must survive both.
    [TestCase("/[a-z]/i.test('K')", true)]
    [TestCase("/[a-z]/i.test('\\u212A')", false)]
    [TestCase("/[\\u212A]/i.test('k')", false)]
    [TestCase("/[\\u017F]/i.test('S')", false)]
    [TestCase("/[s]/i.test('\\u017F')", false)]
    [TestCase("/[\\u03c3]/i.test('\\u03c2')", true)]
    [TestCase("/[\\u0131]/i.test('I')", false)]
    [TestCase("/[i]/i.test('\\u0130')", false)]
    [TestCase("/[\\u00df]/i.test('\\u1e9e')", false)]
    [TestCase("/[a-z]/iu.test('\\u212A')", true)]
    [TestCase("/[a-z]+@/i.exec('xx-AbC@d')[0] === 'AbC@'", true)]
    [TestCase("/[^a-z]+/i.exec('abc-12Z')[0] === '-12'", true)]
    [TestCase("/[\\u0400-\\u04ff]+@/i.exec('\\u0416\\u0436@')[0].length === 3", true)]
    [TestCase("/[a-z]+@[a-z0-9.]+\\.[a-z]{2,}/i.test('sample-123-text')", false)]
    [TestCase("/[a-z]+@[a-z0-9.]+\\.[a-z]{2,}/i.exec('mail Bob@Example.COM now')[0] === 'Bob@Example.COM'", true)]
    public void CaseInsensitiveClassesKeepCanonicalize(string script, bool expected)
    {
        Evaluate(script).AsBoolean().Should().Be(expected);
    }

    // The FIRST-character prefilter now looks through groups, alternations and inner sequences.
    [TestCase("/(?:abc|def|ghi)+\\d*/.exec('xx-defabc12-')[0] === 'defabc12'", true)]
    [TestCase("/(https?):\\/\\/([^\\/\\s]+)/i.exec('see HTTPS://host/x')[2] === 'host'", true)]
    [TestCase("/(?:(?=b)|a)c/.exec('xbac')[0] === 'ac'", true)]
    [TestCase("/(?:x?)+y/.exec('aay')[0] === 'y'", true)]
    [TestCase("/(?<=a)b/.exec('cbab').index === 3", true)]
    [TestCase("/(a)\\1|z/.exec('qaa')[0] === 'aa'", true)]
    public void FirstCharactersSeeThroughGroups(string script, bool expected)
    {
        Evaluate(script).AsBoolean().Should().Be(expected);
    }

    // A /./ run is measured by a range search for its four line terminators, falling back after a few false hits.
    [TestCase("/a.*a/.exec('a\\tb\\ta\\u2028a')[0] === 'a\\tb\\ta'", true)]
    [TestCase("/a.*a/.exec('a\\u4e2d\\u4e2d\\u4e2d\\u4e2d\\u4e2d\\u4e2d\\u4e2d\\u4e2d\\u4e2d\\u4e2da\\rza')[0].length === 12", true)]
    [TestCase("/^.*$/m.exec('x\\t\\t\\t\\t\\t\\t\\t\\t\\t\\ty\\u2029z')[0].length === 12", true)]
    [TestCase("/.*/u.exec('\\u{1F600}\\t\\u{1F600}\\nz')[0].length === 5", true)]
    [TestCase("/a.*b/s.exec('a\\nb')[0] === 'a\\nb'", true)]
    public void DotRunsStopAtEveryLineTerminator(string script, bool expected)
    {
        Evaluate(script).AsBoolean().Should().Be(expected);
    }

    // Split takes the ranges of a pattern without groups a batch at a time.
    [TestCase("JSON.stringify('a;b;c'.split(/;/, 2))", """["a","b"]""")]
    [TestCase("String(('x;'.repeat(100)).split(/;/).length)", "101")]
    [TestCase("JSON.stringify('abc'.split(/x*/))", """["a","b","c"]""")]
    [TestCase("JSON.stringify('a1b22c'.split(/\\d*/))", """["a","b","c"]""")]
    [TestCase("JSON.stringify('\\u{1F600}a'.split(/(?:)/u))", "[\"\U0001F600\",\"a\"]")]
    [TestCase("JSON.stringify('ab'.split(/$/))", """["ab"]""")]
    [TestCase("JSON.stringify(';a;'.split(/;/))", """["","a",""]""")]
    public void SplitWithoutGroupsTakesMatchesInBatches(string script, string expected)
    {
        Evaluate(script).AsString().Should().Be(expected);
    }

    [Test]
    public void SplitWithoutGroupsStillTimesOut()
    {
        var engine = new Engine(o => o.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(50));
        var act = () => engine.Evaluate("('a'.repeat(30) + '!b,').repeat(20).split(/^(?:(?=a)a|a)*b/)");
        act.Should().Throw<System.Text.RegularExpressions.RegexMatchTimeoutException>();
    }

    [Test]
    public void SplitFollowsTheSpecificationsMatcherLoop()
    {
        Evaluate("JSON.stringify('a,b,,c'.split(/,/))").AsString().Should().Be("""["a","b","","c"]""");
        Evaluate("JSON.stringify('abc'.split(/(?:)/))").AsString().Should().Be("""["a","b","c"]""");
        Evaluate("JSON.stringify('\\u{1F600}x'.split(/(?:)/u))").AsString().Should().Be("[\"\U0001F600\",\"x\"]");
        Evaluate("JSON.stringify('A<B>bold</B>and<CODE>coded</CODE>'.split(/<(\\/)?([^<>]+)>/))")
            .AsString().Should().Be("""["A",null,"B","bold","/","B","and",null,"CODE","coded","/","CODE",""]""");
        Evaluate("JSON.stringify('test'.split(/(?:)/, 2))").AsString().Should().Be("""["t","e"]""");
    }

    // Review of #4300: one large input used to grow the shared matcher's frame plan for every later search, on every
    // thread and engine, and keep the storage for the thread's life; exhausting it threw an internal exception type.
    // The lookahead keeps the pattern on the VM: without it the position matcher takes it and needs no frames.
    [Test]
    public void ExhaustingBacktrackingStorageThrowsARangeErrorAndDoesNotGrowTheSharedMatcher()
    {
        var engine = CreateEngineForExhaustion();
        var error = engine.Evaluate("""
            try { /"(?:[^"\\]|\\.)*(?=")"/.exec('"' + 'a'.repeat(2000000) + '"'); 'no error' }
            catch (e) { e.name + ': ' + e.message }
            """).AsString();
        error.Should().Be("RangeError: Maximum regular expression backtracking depth exceeded");

        // The next search of the same pattern runs from the small, shared plan.
        engine.Evaluate("""/"(?:[^"\\]|\\.)*(?=")"/.exec('x"ab"y')[0]""").AsString().Should().Be("\"ab\"");
        var matcher = Jint.Runtime.RegExp.JintRegExpEngine.Compile("\"(?:[^\"\\\\]|\\\\.)*(?=\")\"", Jint.Runtime.RegExp.RegExpFlags.None);
        var groups = new Jint.Runtime.RegExp.GregsEx.RegexCapture[matcher.CaptureCount];
        var big = "\"" + string.Concat(Enumerable.Repeat("a\\\"b", 20_000)) + "\"";
        matcher.TryMatch(big, 0, null, groups).Should().BeTrue();
        groups[0].Length.Should().Be(big.Length);
        matcher.PlannedFrames.Should().BeLessThan(20_000, "growth beyond the retained ceiling stays with the search");
    }

    [Test]
    public void ARangeErrorFromTheMatcherIsCatchableInScript()
    {
        CreateEngineForExhaustion().Evaluate("""
            var n = 0;
            for (var i = 0; i < 3; i++) {
                try { /"(?:[^"\\]|\\.)*(?=")"/.test('"' + 'ab'.repeat(1000000) + '"'); } catch (e) { if (e instanceof RangeError) n++; }
            }
            n
            """).AsNumber().Should().Be(3);
    }

    // The position matcher keeps no choice for a deterministic pattern, so a long run needs no backtracking storage:
    // main's .NET engine matched these, where the VM threw a RangeError.
    [TestCase("""/"(?:[^"\\]|\\.)*"/.exec('"' + 'a'.repeat(2000000) + '"')[0].length""", 2000002)]
    [TestCase("""/(a|b)*x/.exec('ab'.repeat(300000) + 'x')[0].length""", 600001)]
    [TestCase("""/(?:a|a)*b/.exec('a'.repeat(600000) + 'b')[0].length""", 600001)]
    public void ThePositionMatcherNeedsNoFramesForALongRun(string script, int expected)
    {
        Evaluate(script).AsNumber().Should().Be(expected);
    }

    // Review of #4300: RegExp.prototype[@@search] goes through RegExpBuiltinExec, which updates the legacy statics.
    [TestCase("'zzq'.match(/(z)/); 'xaby'.search(/(a)(b)/); RegExp.$1 + RegExp.$2 + '|' + RegExp.lastMatch", "ab|ab")]
    [TestCase("'zzq'.match(/(z)/); 'xaby'.search(/b/); JSON.stringify(RegExp.$1) + '|' + RegExp.lastMatch + '|' + RegExp.leftContext", "\"\"|b|xa")]
    [TestCase("'zzq'.match(/(z)/); 'xaby'.search(/nope/); RegExp.$1", "z")]
    public void SearchUpdatesTheLegacyStatics(string script, string expected)
    {
        Evaluate(script).AsString().Should().Be(expected);
    }

    // Review of #4300: compiling a script-supplied pattern runs under the regex timeout, as a compile-work budget.
    [Test]
    public void CompilingRunsUnderTheRegexTimeout()
    {
        var tight = new Engine(o => o.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(1));
        var act = () => tight.Evaluate("new RegExp('[\\\\p{L}--\\\\p{Lu}]'.repeat(1500) + 'tight', 'iv')");
        act.Should().Throw<System.Text.RegularExpressions.RegexMatchTimeoutException>();

        // An ordinary pattern is far below the budget's floor, whatever the timeout.
        tight.Evaluate("new RegExp('[a-z]+@[a-z0-9.]+\\\\.[a-z]{2,}', 'i').test('a@b.cd')").AsBoolean().Should().BeTrue();
    }

    [Test]
    public void TheEmptyJsRegExpConstructorBuildsAUsableMatcher()
    {
        new JsRegExp(new Engine()).Matcher.Should().NotBeNull();
    }

    // Review of #4300: the initial plan was 64 frames whatever its storage cost, so a pattern with enough groups kept
    // more than RetainedScratchInts in every thread's scratch before its first search. Since GregsEx #4 a frame is a
    // small fixed width and the registers are the fixed part, so the boundary is the group count.
    [Test]
    public void APatternWhoseStorageExceedsTheRetainedCapStartsAtOneFrame()
    {
        var thousands = Jint.Runtime.RegExp.JintRegExpEngine.Compile(string.Concat(Enumerable.Repeat("(a)", 3000)), Jint.Runtime.RegExp.RegExpFlags.None);
        thousands.PlannedFrames.Should().Be(64);
        var groups = new Jint.Runtime.RegExp.GregsEx.RegexCapture[thousands.CaptureCount];
        thousands.TryMatch(new string('a', 3000), 0, null, groups).Should().BeTrue();

        // Registers alone over the cap: the plan is one frame, and every search brings storage of its own.
        var huge = Jint.Runtime.RegExp.JintRegExpEngine.Compile(string.Concat(Enumerable.Repeat("(a)", 140_000)), Jint.Runtime.RegExp.RegExpFlags.None);
        huge.PlannedFrames.Should().Be(1);
        groups = new Jint.Runtime.RegExp.GregsEx.RegexCapture[huge.CaptureCount];
        huge.TryMatch(new string('a', 140_000), 0, null, groups).Should().BeTrue();
        groups[140_000].Index.Should().Be(139_999);
    }

    // The x64 gate on #4300 (string-tagcloud, string-unpack-code). A non-multiline ^ inside an alternation no longer
    // widens the FIRST set; position 0 is still tried.
    [TestCase("' [x'.match(/(?:^|:|,)(?:\\s*\\[)+/)[0] === ' ['", true)]
    [TestCase("'a:  [x'.match(/(?:^|:|,)(?:\\s*\\[)+/).index === 1", true)]
    [TestCase("'a  [x'.match(/(?:^|:|,)(?:\\s*\\[)+/) === null", true)]
    [TestCase("'a\\n[x'.match(/(?:^|:)\\[/m)[0] === '['", true)]
    [TestCase("'a\\n[x'.match(/(?:^|:)\\[/) === null", true)]
    [TestCase("'aba'.replace(/(?:^|b)a/g, 'X') === 'XX'", true)]
    [TestCase("(function () { var re = /(?:^|:)x/g; re.lastIndex = 1; return re.exec('x:x').index; })() === 1", true)]
    [TestCase("/(?:^)?x/.exec('ax').index === 1", true)]
    // An alternative skips a branch whose start excludes the current character.
    [TestCase("JSON.stringify('[\"ab\", true, -1.5e3, null, \"x\\\\\"y\"]'.match(/\"[^\"\\\\\\n\\r]*\"|true|false|null|-?\\d+(?:\\.\\d*)?(:?[eE][+\\-]?\\d+)?/g)) === JSON.stringify(['\"ab\"', 'true', '-1.5e3', 'null', '\"y\"'])", true)]
    [TestCase("/(?:a|(b))+c/.exec('abac')[1] === undefined", true)]
    [TestCase("/(?:x|\\b)y/.exec('a y').index === 2", true)]
    [TestCase("/(?:k|z)/i.exec('\\u212A') === null && /(?:k|z)/iu.exec('\\u212A') !== null", true)]
    [TestCase("/(?:a|$)/.exec('b').index === 1", true)]
    // \b around a literal, and \b\w+\b, run on their plans.
    [TestCase("'ab abc cab ab_ ab'.replace(/\\bab\\b/g, 'X') === 'X abc cab ab_ X'", true)]
    [TestCase("'a2v b 2v,2vx x2v 2v'.replace(/\\b2v\\b/g, '#') === 'a2v b #,2vx x2v #'", true)]
    [TestCase("/\\b-/.exec(' -a-').index === 3", true)]
    [TestCase("/\\bk\\b/iu.exec('\\u212Ak k').index === 3", true)] // both K and k are word characters under iu
    [TestCase("(function () { var y = /\\bab\\b/y; y.lastIndex = 2; return y.exec('xx ab'); })() === null", true)]
    [TestCase("JSON.stringify('ab cd_e f-9'.match(/\\b\\w+\\b/g)) === '[\"ab\",\"cd_e\",\"f\",\"9\"]'", true)]
    [TestCase("(function () { var g = /\\b\\w+\\b/g; g.lastIndex = 1; return g.exec('abc de').index; })() === 4", true)]
    [TestCase("(function () { var y = /\\b\\w+\\b/y; y.lastIndex = 1; return y.exec('abc de'); })() === null", true)]
    [TestCase("JSON.stringify('a\\u017Fb'.match(/\\b\\w+\\b/giu)) === '[\"a\\u017Fb\"]'", true)]
    [TestCase("'abcd'.match(/\\b\\w{1,2}\\b/) === null", true)]
    // ASCII-only classes share their bitmap across compiles.
    [TestCase("/[A-Z]+/i.exec('1 aBc').index === 2 && /[a-z]+/.exec('ABC def').index === 4", true)]
    public void GatedScriptShapesMatchAsBefore(string script, bool expected)
    {
        Evaluate(script).AsBoolean().Should().Be(expected);
    }

    // What every kind of search finds, one after the other: exec, test, a sticky match at each index (index+length),
    // global replace, search and split.
    private const string DescribeEverySearch = """
        function describe(pattern, flags, input) {
            var show = m => m === null ? 'null' : m.index + JSON.stringify(Array.from(m));
            var plain = new RegExp(pattern, flags), sticky = new RegExp(pattern, flags + 'y'), all = new RegExp(pattern, flags + 'g'), starts = [];
            for (var i = 0; i <= input.length; i++) {
                sticky.lastIndex = i;
                var m = sticky.exec(input);
                if (m !== null) starts.push(i + '+' + m[0].length);
            }
            return 'exec ' + show(plain.exec(input)) + ' test ' + plain.test(input) + ' sticky ' + starts.join() +
                ' replace ' + input.replace(all, '<$&>') + ' search ' + input.search(plain) + ' split ' + JSON.stringify(input.split(plain));
        }
        """;

    // Every expected answer is Node 26's, for each of the comma-separated flags.
    private static void EverySearchShouldFind(string pattern, string flags, string input, string expected)
    {
        var engine = new Engine();
        engine.Execute(DescribeEverySearch);
        foreach (var each in flags.Split(','))
        {
            engine.Invoke("describe", pattern, each, input).AsString().Should().Be(expected, "of the flags '{0}'", each);
        }
    }

    // A leading alternation of literals before a literal runs on the atomic-sequence plan, which tries one branch. It
    // took the first in source order: forwards (sticky, ^) that is the wrong one when an earlier branch is a prefix of a
    // later one, and backwards from the literal (a search) when it is a suffix. The last rows are the same alternations
    // where that plan does not take them.
    [TestCase("^(?:http|https)://", ",u,v", "https://a.b", """exec 0["https://"] test true sticky 0+8 replace <https://>a.b search 0 split ["","a.b"]""")]
    [TestCase("^(?:http|https)://", ",u,v", "http://a.b", """exec 0["http://"] test true sticky 0+7 replace <http://>a.b search 0 split ["","a.b"]""")]
    [TestCase("(?:http|https)://", ",u,v", "see https://a.b", """exec 4["https://"] test true sticky 4+8 replace see <https://>a.b search 4 split ["see ","a.b"]""")]
    [TestCase("(a|ab)xy", ",u,v", "abxy", """exec 0["abxy","ab"] test true sticky 0+4 replace <abxy> search 0 split ["","ab",""]""")]
    [TestCase("^(a|ab)xy", ",u,v", "abxy", """exec 0["abxy","ab"] test true sticky 0+4 replace <abxy> search 0 split ["","ab",""]""")]
    [TestCase("(a|ab)xy$", ",u,v", "zabxy", """exec 1["abxy","ab"] test true sticky 1+4 replace z<abxy> search 1 split ["z","ab",""]""")]
    [TestCase("(a|abab)xy", ",u,v", "zababxy", """exec 1["ababxy","abab"] test true sticky 1+6 replace z<ababxy> search 1 split ["z","abab",""]""")]
    [TestCase("(a|ab|abb)x", ",u,v", "abbx-abx-ax", """exec 0["abbx","abb"] test true sticky 0+4,5+3,9+2 replace <abbx>-<abx>-<ax> search 0 split ["","abb","-","ab","-","a",""]""")]
    [TestCase("(?:a|ab)(?:x)(y)", ",u,v", "abxy", """exec 0["abxy","y"] test true sticky 0+4 replace <abxy> search 0 split ["","y",""]""")]
    [TestCase("^(?:a|ab)-[0-9]+$", ",u,v", "ab-12", """exec 0["ab-12"] test true sticky 0+5 replace <ab-12> search 0 split ["",""]""")]
    [TestCase("(a|ab)x[yz]*", ",u,v", "abxyzy", """exec 0["abxyzy","ab"] test true sticky 0+6 replace <abxyzy> search 0 split ["","ab",""]""")]
    [TestCase("(a|ab)x[yz]{1,2}$", ",u,v", "abxyz", """exec 0["abxyz","ab"] test true sticky 0+5 replace <abxyz> search 0 split ["","ab",""]""")]
    [TestCase("(is|this)_a", ",u,v", "this_a", """exec 0["this_a","this"] test true sticky 0+6,2+4 replace <this_a> search 0 split ["","this",""]""")]
    [TestCase("(?:script|javascript):", ",u,v", "javascript:x", """exec 0["javascript:"] test true sticky 0+11,4+7 replace <javascript:>x search 0 split ["","x"]""")]
    [TestCase("(b|ab)xy", ",u,v", "abxy", """exec 0["abxy","ab"] test true sticky 0+4,1+3 replace <abxy> search 0 split ["","ab",""]""")]
    [TestCase("^(b|ab)xy", ",u,v", "abxy", """exec 0["abxy","ab"] test true sticky 0+4 replace <abxy> search 0 split ["","ab",""]""")]
    [TestCase("(b|ab|cab)xy", ",u,v", "zcabxy", """exec 1["cabxy","cab"] test true sticky 1+5,2+4,3+3 replace z<cabxy> search 1 split ["z","cab",""]""")]
    [TestCase("(cat|concat)enate", ",u,v", "concatenate cat", """exec 0["concatenate","concat"] test true sticky 0+11,3+8 replace <concatenate> cat search 0 split ["","concat"," cat"]""")]
    [TestCase("(b|ab)xy$", ",u,v", "abxy", """exec 0["abxy","ab"] test true sticky 0+4,1+3 replace <abxy> search 0 split ["","ab",""]""")]
    [TestCase("(b|ab)x[yz]+", ",u,v", "abxabxyz", """exec 3["abxyz","ab"] test true sticky 3+5,4+4 replace abx<abxyz> search 3 split ["abx","ab",""]""")]
    [TestCase("(b|ab)x(y)", ",u,v", "abx-abxy", """exec 4["abxy","ab","y"] test true sticky 4+4,5+3 replace abx-<abxy> search 4 split ["abx-","ab","y",""]""")]
    [TestCase("(a|ba|bab|a)x", ",u,v", "babax-babx", """exec 2["bax","ba"] test true sticky 2+3,3+2,6+4 replace ba<bax>-<babx> search 2 split ["ba","ba","-","bab",""]""")]
    [TestCase("(https|http)://", ",u,v", "http://https://", """exec 0["http://","http"] test true sticky 0+7,7+8 replace <http://><https://> search 0 split ["","http","","https",""]""")]
    [TestCase("(ab|b)xy", ",u,v", "abxy-bxy", """exec 0["abxy","ab"] test true sticky 0+4,1+3,5+3 replace <abxy>-<bxy> search 0 split ["","ab","-","b",""]""")]
    [TestCase("(ab|cd)xy", ",u,v", "abcdxy", """exec 2["cdxy","cd"] test true sticky 2+4 replace ab<cdxy> search 2 split ["ab","cd",""]""")]
    [TestCase("(1|21)-", ",i,u,v,iu", "21-1-", """exec 0["21-","21"] test true sticky 0+3,1+2,3+2 replace <21-><1-> search 0 split ["","21","","1",""]""")]
    [TestCase("(1|12)-", ",i,u,v,iu", "12-1-", """exec 0["12-","12"] test true sticky 0+3,3+2 replace <12-><1-> search 0 split ["","12","","1",""]""")]
    [TestCase("^(?:1|12)-3", ",i,u,v,iu", "12-3", """exec 0["12-3"] test true sticky 0+4 replace <12-3> search 0 split ["",""]""")]
    [TestCase("(é|éà)x", ",u,v", "éàx", """exec 0["éàx","éà"] test true sticky 0+3 replace <éàx> search 0 split ["","éà",""]""")]
    [TestCase("(и|ми)р", ",u,v", "мир", """exec 0["мир","ми"] test true sticky 0+3,1+2 replace <мир> search 0 split ["","ми",""]""")]
    [TestCase("(中|中文)字", ",u,v", "中文字", """exec 0["中文字","中文"] test true sticky 0+3 replace <中文字> search 0 split ["","中文",""]""")]
    [TestCase("(文|中文)字", ",u,v", "中文字", """exec 0["中文字","中文"] test true sticky 0+3,1+2 replace <中文字> search 0 split ["","中文",""]""")]
    [TestCase("(?:😀|😀😁)-", "", "😀😁-", """exec 0["😀😁-"] test true sticky 0+5 replace <😀😁-> search 0 split ["",""]""")]
    [TestCase("(?:😀|😀😁)-", "u,v", "😀😁-", """exec 0["😀😁-"] test true sticky 0+5,1+5 replace <😀😁-> search 0 split ["",""]""")]
    [TestCase("(😁|😀😁)-", "", "😀😁-", """exec 0["😀😁-","😀😁"] test true sticky 0+5,2+3 replace <😀😁-> search 0 split ["","😀😁",""]""")]
    [TestCase("(😁|😀😁)-", "u,v", "😀😁-", """exec 0["😀😁-","😀😁"] test true sticky 0+5,1+5,2+3,3+3 replace <😀😁-> search 0 split ["","😀😁",""]""")]
    [TestCase("(a|ab)b", ",u,v", "abb", """exec 0["ab","a"] test true sticky 0+2 replace <ab>b search 0 split ["","a","b"]""")]
    [TestCase("(b|ab)a", ",u,v", "aba", """exec 0["aba","ab"] test true sticky 0+3,1+2 replace <aba> search 0 split ["","ab",""]""")]
    [TestCase("z(a|ab)xy", ",i,u,v,iu", "zabxy", """exec 0["zabxy","ab"] test true sticky 0+5 replace <zabxy> search 0 split ["","ab",""]""")]
    [TestCase("z(b|ab)xy", ",i,u,v,iu", "zabxy", """exec 0["zabxy","ab"] test true sticky 0+5 replace <zabxy> search 0 split ["","ab",""]""")]
    [TestCase("(a|ab)[x]y", ",u,v", "abxy", """exec 0["abxy","ab"] test true sticky 0+4 replace <abxy> search 0 split ["","ab",""]""")]
    [TestCase("(?:(a|ab)xy)+", ",i,u,v,iu", "abxyaxy", """exec 0["abxyaxy","a"] test true sticky 0+7,4+3 replace <abxyaxy> search 0 split ["","a",""]""")]
    [TestCase("(?<=(a|ab)x)y", ",i,u,v,iu", "abxy", """exec 3["y","ab"] test true sticky 3+1 replace abx<y> search 3 split ["abx","ab",""]""")]
    [TestCase("(?<=(b|ab)x)y", ",i,u,v,iu", "abxy", """exec 3["y","b"] test true sticky 3+1 replace abx<y> search 3 split ["abx","b",""]""")]
    [TestCase("(?<=^(?:b|ab)x)y", ",i,u,v,iu", "abxy", """exec 3["y"] test true sticky 3+1 replace abx<y> search 3 split ["abx",""]""")]
    [TestCase("(?=(a|ab)x)a", ",i,u,v,iu", "abx", """exec 0["a","ab"] test true sticky 0+1 replace <a>bx search 0 split ["","ab","bx"]""")]
    [TestCase("(a|ab)xy", "i,iu,iv", "ABXY", """exec 0["ABXY","AB"] test true sticky 0+4 replace <ABXY> search 0 split ["","AB",""]""")]
    [TestCase("(b|ab)xy", "i,iu,iv", "ABXY", """exec 0["ABXY","AB"] test true sticky 0+4,1+3 replace <ABXY> search 0 split ["","AB",""]""")]
    [TestCase("^(?:http|https)://", "i,iu,iv", "HTTPS://", """exec 0["HTTPS://"] test true sticky 0+8 replace <HTTPS://> search 0 split ["",""]""")]
    public void AlternativesThatOverlapAreAllTried(string pattern, string flags, string input, string expected)
        => EverySearchShouldFind(pattern, flags, input, expected);

    // A search that begins inside the longest branch has the shorter one as its match.
    [TestCase("(is|this)_a", "g", 1, "2 is_a,is")]
    [TestCase("(is|this)_a", "g", 2, "2 is_a,is")]
    [TestCase("(is|this)_a", "g", 3, "null")]
    [TestCase("(is|this)_a", "y", 1, "null")]
    [TestCase("(is|this)_a", "y", 2, "2 is_a,is")]
    [TestCase("(is|this)_a", "y", 3, "null")]
    [TestCase("(this|is)_a", "g", 1, "2 is_a,is")]
    [TestCase("(this|is)_a", "g", 2, "2 is_a,is")]
    [TestCase("(this|is)_a", "g", 3, "null")]
    [TestCase("(this|is)_a", "y", 1, "null")]
    [TestCase("(this|is)_a", "y", 2, "2 is_a,is")]
    [TestCase("(this|is)_a", "y", 3, "null")]
    public void AnAlternativeMayNotBeginBeforeLastIndex(string pattern, string flags, int lastIndex, string expected)
    {
        new Engine().SetValue("pattern", pattern).SetValue("flags", flags).SetValue("lastIndex", lastIndex)
            .Evaluate("var r = new RegExp(pattern, flags); r.lastIndex = lastIndex; var m = r.exec('this_a'); m === null ? 'null' : m.index + ' ' + m.join()")
            .AsString().Should().Be(expected);
    }

    // Two atoms with the same class share its bitmap, and the position matcher compared only the ASCII half of a shared
    // one: it called the two disjoint and kept no choice to come back to.
    [TestCase("[а-я]+[а-я]1", ",i,u,v,iu", "привет1", """exec 0["привет1"] test true sticky 0+7,1+6,2+5,3+4,4+3 replace <привет1> search 0 split ["",""]""")]
    [TestCase("([а-я]+)([а-я])$", ",i,u,v,iu", "привет", """exec 0["привет","приве","т"] test true sticky 0+6,1+5,2+4,3+3,4+2 replace <привет> search 0 split ["","приве","т",""]""")]
    [TestCase("^([а-я]+)([а-я])$", ",i,u,v,iu", "привет", """exec 0["привет","приве","т"] test true sticky 0+6 replace <привет> search 0 split ["","приве","т",""]""")]
    [TestCase("([а-я]1|[а-я]2)", ",i,u,v,iu", "я1я2", """exec 0["я1","я1"] test true sticky 0+2,2+2 replace <я1><я2> search 0 split ["","я1","","я2",""]""")]
    [TestCase("[а-я]*[а-я]т", ",i,u,v,iu", "привет мир", """exec 0["привет"] test true sticky 0+6,1+5,2+4,3+3,4+2 replace <привет> мир search 0 split [""," мир"]""")]
    [TestCase("[а-я]+?[а-я]1", ",i,u,v,iu", "привет1", """exec 0["привет1"] test true sticky 0+7,1+6,2+5,3+4,4+3 replace <привет1> search 0 split ["",""]""")]
    [TestCase("([а-я]{1,3})([а-я]+)", ",i,u,v,iu", "привет", """exec 0["привет","при","вет"] test true sticky 0+6,1+5,2+4,3+3,4+2 replace <привет> search 0 split ["","при","вет",""]""")]
    [TestCase("([а-я]?)([а-я])1", ",i,u,v,iu", "ет1т1", """exec 0["ет1","е","т"] test true sticky 0+3,1+2,3+2 replace <ет1><т1> search 0 split ["","е","т","","","т",""]""")]
    [TestCase("(?:[а-я]-|[а-я])м", ",i,u,v,iu", "а-мам", """exec 0["а-м"] test true sticky 0+3,3+2 replace <а-м><ам> search 0 split ["","",""]""")]
    [TestCase("B([é]-x|[é])a", ",i,u,v,iu", "Béa", """exec 0["Béa","é"] test true sticky 0+3 replace <Béa> search 0 split ["","é",""]""")]
    [TestCase("[é]+[é]1", ",i,u,v,iu", "ééé1", """exec 0["ééé1"] test true sticky 0+4,1+3 replace <ééé1> search 0 split ["",""]""")]
    [TestCase("[à-ü]+[à-ü]1", ",i,u,v,iu", "éàü1", """exec 0["éàü1"] test true sticky 0+4,1+3 replace <éàü1> search 0 split ["",""]""")]
    [TestCase("[一-龥]+[一-龥]1", ",i,u,v,iu", "中文字1", """exec 0["中文字1"] test true sticky 0+4,1+3 replace <中文字1> search 0 split ["",""]""")]
    [TestCase("([一-龥]1|[一-龥]2)", ",i,u,v,iu", "中1文2", """exec 0["中1","中1"] test true sticky 0+2,2+2 replace <中1><文2> search 0 split ["","中1","","文2",""]""")]
    [TestCase("""[^\x00-\x7f]+[^\x00-\x7f]1""", ",i,u,v,iu", "привет1", """exec 0["привет1"] test true sticky 0+7,1+6,2+5,3+4,4+3 replace <привет1> search 0 split ["",""]""")]
    [TestCase("""[\u0100-\uffff]+[\u0100-\uffff]a""", ",u,v", "中文a", """exec 0["中文a"] test true sticky 0+3 replace <中文a> search 0 split ["",""]""")]
    [TestCase("""[\ud800-\udfff]+[\ud800-\udfff]1""", "", "😀😁1", """exec 0["😀😁1"] test true sticky 0+5,1+4,2+3 replace <😀😁1> search 0 split ["",""]""")]
    [TestCase("[😀-😂]+[😀-😂]1", "u,v", "😀😁1", """exec 0["😀😁1"] test true sticky 0+5,1+5 replace <😀😁1> search 0 split ["",""]""")]
    [TestCase("z[а-я]+[а-я]1", ",i,u,v,iu", "zпривет1", """exec 0["zпривет1"] test true sticky 0+8 replace <zпривет1> search 0 split ["",""]""")]
    [TestCase("(?<=[а-я]+[а-я])1", ",i,u,v,iu", "привет1", """exec 6["1"] test true sticky 6+1 replace привет<1> search 6 split ["привет",""]""")]
    [TestCase("(?<=([а-я]1|[а-я]2))-", ",i,u,v,iu", "я1-я2-", """exec 2["-","я1"] test true sticky 2+1,5+1 replace я1<->я2<-> search 2 split ["я1","я1","я2","я2",""]""")]
    [TestCase("[а-я]+[а-я](?=1)", ",i,u,v,iu", "привет1", """exec 0["привет"] test true sticky 0+6,1+5,2+4,3+3,4+2 replace <привет>1 search 0 split ["","1"]""")]
    [TestCase("[а-я]+[а-яё]1", ",i,u,v,iu", "привет1", """exec 0["привет1"] test true sticky 0+7,1+6,2+5,3+4,4+3 replace <привет1> search 0 split ["",""]""")]
    [TestCase("[а-п]+[п-я]1", ",i,u,v,iu", "пап1", """exec 0["пап1"] test true sticky 0+4,1+3 replace <пап1> search 0 split ["",""]""")]
    [TestCase("[1а-я]+[1а-я]-", ",i,u,v,iu", "привет-", """exec 0["привет-"] test true sticky 0+7,1+6,2+5,3+4,4+3 replace <привет-> search 0 split ["",""]""")]
    [TestCase("[а-я]+т1", ",i,u,v,iu", "привет1", """exec 0["привет1"] test true sticky 0+7,1+6,2+5,3+4,4+3 replace <привет1> search 0 split ["",""]""")]
    public void ANonAsciiClassOverlapsItself(string pattern, string flags, string input, string expected)
        => EverySearchShouldFind(pattern, flags, input, expected);

    // A run shorter than the minimum is left behind with the character that ended it. When that was a surrogate pair, the
    // search went on at its trail half, where no match begins under u and v.
    [TestCase("[^😀]{2}", "u,v", "a😀b", """exec null test false sticky  replace a😀b search -1 split ["a😀b"]""")]
    [TestCase("[^😀]{2,}", "u,v", "a😀b1-😀", """exec 3["b1-"] test true sticky 3+3,4+2 replace a😀<b1->😀 search 3 split ["a😀","😀"]""")]
    [TestCase("""(\P{L}{2})""", "u,v", "1𝒜23", """exec 3["23","23"] test true sticky 3+2 replace 1𝒜<23> search 3 split ["1𝒜","23",""]""")]
    [TestCase("[^😀]{2}", "u,v,iu,iv", "a😀😀b1", """exec 5["b1"] test true sticky 5+2 replace a😀😀<b1> search 5 split ["a😀😀",""]""")]
    [TestCase("[^😀]{2}", "", "a😀b1", """exec 3["b1"] test true sticky 3+2 replace a😀<b1> search 3 split ["a😀",""]""")]
    [TestCase("[^😀]{3}", "u,v", "ab😀cde", """exec 4["cde"] test true sticky 4+3 replace ab😀<cde> search 4 split ["ab😀",""]""")]
    [TestCase("[^😀]{2,}", "u,v", "1😀😁2😀34", """exec 3["😁2"] test true sticky 3+3,4+3,8+2 replace 1😀<😁2>😀<34> search 3 split ["1😀","😀",""]""")]
    [TestCase("""[^\p{Emoji}]{2}""", "u,v", "a😀cd", """exec 3["cd"] test true sticky 3+2 replace a😀<cd> search 3 split ["a😀",""]""")]
    [TestCase("([^😀]{3})", "u,v", "ab😀cde", """exec 4["cde","cde"] test true sticky 4+3 replace ab😀<cde> search 4 split ["ab😀","cde",""]""")]
    [TestCase("[^😀]{2}?", "u,v", "a😀cd", """exec 3["cd"] test true sticky 3+2 replace a😀<cd> search 3 split ["a😀",""]""")]
    [TestCase("[😀]{2}", "u,v", "😀a😀😀b", """exec 3["😀😀"] test true sticky 3+4,4+4 replace 😀a<😀😀>b search 3 split ["😀a","b"]""")]
    [TestCase("[😀-😂]{2}", "u,v", "a😀b😀😁c", """exec 4["😀😁"] test true sticky 4+4,5+4 replace a😀b<😀😁>c search 4 split ["a😀b","c"]""")]
    [TestCase("([😀-😂]{2,})", "u,v", "😀1😃😀😁😂", """exec 5["😀😁😂","😀😁😂"] test true sticky 5+6,6+6,7+4,8+4 replace 😀1😃<😀😁😂> search 5 split ["😀1😃","😀😁😂",""]""")]
    [TestCase("[😀-😂]{3}", "u,v", "😀😁a😀😁", """exec null test false sticky  replace 😀😁a😀😁 search -1 split ["😀😁a😀😁"]""")]
    public void ASearchPastAShortRunSkipsAWholePair(string pattern, string flags, string input, string expected)
        => EverySearchShouldFind(pattern, flags, input, expected);

    // A lastIndex between the halves of a pair stands for the pair, under u and v.
    [TestCase("[^😀]{2}", "a😀bcd", "3 3 3 3 4 null null", "null null null 3 4 null null")]
    [TestCase("[😀-😂]{2}", "a😀😁😂", "1 1 1 3 3 null null null", "null 1 1 3 3 null null null")]
    public void ASearchMayBeginInsideAPair(string pattern, string input, string search, string sticky)
    {
        var engine = new Engine().SetValue("pattern", pattern).SetValue("input", input);
        foreach (var flags in new[] { "gu", "gv", "yu", "yv" })
        {
            engine.SetValue("flags", flags).Evaluate("""
                var r = new RegExp(pattern, flags), found = [];
                for (var i = 0; i <= input.length; i++) {
                    r.lastIndex = i;
                    var m = r.exec(input);
                    found.push(m === null ? 'null' : m.index);
                }
                found.join(' ')
                """).AsString().Should().Be(flags[0] == 'g' ? search : sticky, "of the flags '{0}'", flags);
        }
    }

    // A class without members gives the engine an empty SearchValues, which the one for net472 and netstandard could not
    // build: the OverflowException reached the host.
    [TestCase("a+[]", ",i,u,v,iu", "aab", """exec null test false sticky  replace aab search -1 split ["aab"]""")]
    [TestCase("a*[]|b", ",i,u,v,iu", "aab", """exec 2["b"] test true sticky 2+1 replace aa<b> search 2 split ["aa",""]""")]
    [TestCase("(?:a+|[])b", ",i,u,v,iu", "aab", """exec 0["aab"] test true sticky 0+3,1+2 replace <aab> search 0 split ["",""]""")]
    [TestCase("a[]*b", ",i,u,v,iu", "aab-b", """exec 1["ab"] test true sticky 1+2 replace a<ab>-b search 1 split ["a","-b"]""")]
    [TestCase("[]", ",i,u,v,iu", "a", """exec null test false sticky  replace a search -1 split ["a"]""")]
    [TestCase("[]+|a", ",i,u,v,iu", "ba", """exec 1["a"] test true sticky 1+1 replace b<a> search 1 split ["b",""]""")]
    [TestCase("(a+)[]?b", ",i,u,v,iu", "aab", """exec 0["aab","aa"] test true sticky 0+3,1+2 replace <aab> search 0 split ["","aa",""]""")]
    [TestCase("a{2,}[]", ",i,u,v,iu", "aaa", """exec null test false sticky  replace aaa search -1 split ["aaa"]""")]
    [TestCase("[ab]+[]", ",i,u,v,iu", "ab", """exec null test false sticky  replace ab search -1 split ["ab"]""")]
    [TestCase("[ab]+[]|c", ",i,u,v,iu", "abc", """exec 2["c"] test true sticky 2+1 replace ab<c> search 2 split ["ab",""]""")]
    [TestCase("(?<=[])a|b", ",i,u,v,iu", "ab", """exec 1["b"] test true sticky 1+1 replace a<b> search 1 split ["a",""]""")]
    [TestCase("(?:[]|a)+b", ",i,u,v,iu", "aab", """exec 0["aab"] test true sticky 0+3,1+2 replace <aab> search 0 split ["",""]""")]
    [TestCase("a+(?:[]|b)", ",i,u,v,iu", "aab", """exec 0["aab"] test true sticky 0+3,1+2 replace <aab> search 0 split ["",""]""")]
    [TestCase("""[^\s\S]|a""", ",i,u,v,iu", "ba", """exec 1["a"] test true sticky 1+1 replace b<a> search 1 split ["b",""]""")]
    [TestCase("""a+[^\s\S]""", ",i,u,v,iu", "aab", """exec null test false sticky  replace aab search -1 split ["aab"]""")]
    [TestCase("[а-я]+[]", ",i,u,v,iu", "пп", """exec null test false sticky  replace пп search -1 split ["пп"]""")]
    public void AnEmptyClassMatchesNothing(string pattern, string flags, string input, string expected)
        => EverySearchShouldFind(pattern, flags, input, expected);

    // A search for a literal behind one more character looks for the literal first and then at the character before it.
    // Where most hits have the wrong character there, it goes on to the next place that has a right one. The last rows
    // have a start that this cannot test, or a second alternative.
    [TestCase("[;}]  (?=c)", ",i", "a;  b  }  c;  c;c", """exec 7["}  "] test true sticky 7+3,11+3 replace a;  b  <}  >c<;  >c;c search 7 split ["a;  b  ","c","c;c"]""")]
    [TestCase("([;}])(  )(?=c)", ",i", "  ;  c  }  c", """exec 2[";  ",";","  "] test true sticky 2+3,8+3 replace   <;  >c  <}  >c search 2 split ["  ",";","  ","c  ","}","  ","c"]""")]
    [TestCase("[ab]xy(?=c)", ",i", "xyxyaxyxybxyc", """exec 9["bxy"] test true sticky 9+3 replace xyxyaxyxy<bxy>c search 9 split ["xyxyaxyxy","c"]""")]
    [TestCase("[ab]xy(?=c)", ",i", "xyxyxyxy", """exec null test false sticky  replace xyxyxyxy search -1 split ["xyxyxyxy"]""")]
    [TestCase("""\w{2}tion(?!s)""", ",i", "-tion otion option options action", """exec 12["option"] test true sticky 12+6,27+6 replace -tion otion <option> options <action> search 12 split ["-tion otion "," options ",""]""")]
    [TestCase(".--(?=x)", ",i", "--x\n--xa--x", "exec 7[\"a--\"] test true sticky 7+3 replace --x\n--x<a-->x search 7 split [\"--x\\n--x\",\"x\"]")]
    [TestCase("[^-]--(?=x)", ",i", "---xa--x--x", """exec 4["a--"] test true sticky 4+3,7+3 replace ---x<a--><x-->x search 4 split ["---x","","x"]""")]
    [TestCase("[Ѐ-࿿]--(?=x)", ",i", "a--xж--xж--y", """exec 4["ж--"] test true sticky 4+3 replace a--x<ж-->xж--y search 4 split ["a--x","xж--y"]""")]
    [TestCase("(?!b)[ab]--(?=x)", ",i", "b--xa--x", """exec 4["a--"] test true sticky 4+3 replace b--x<a-->x search 4 split ["b--x","x"]""")]
    [TestCase("""\b[ab]--(?=x)""", ",i", "ba--x a--x", """exec 6["a--"] test true sticky 6+3 replace ba--x <a-->x search 6 split ["ba--x ","x"]""")]
    [TestCase("k--(?=x)", "i", "x--k--yK--X--xk--x", """exec 7["K--"] test true sticky 7+3,14+3 replace x--k--y<K-->X--x<k-->x search 7 split ["x--k--y","X--x","x"]""")]
    [TestCase("(k)--(?=x)", "i", "--x--x--x", """exec null test false sticky  replace --x--x--x search -1 split ["--x--x--x"]""")]
    [TestCase("ж--(?=x)", "i", "ж--yЖ--x", """exec 4["Ж--"] test true sticky 4+3 replace ж--y<Ж-->x search 4 split ["ж--y","x"]""")]
    [TestCase("(?:k)[;]--(?=x)", "i", "k;--K;--x", """exec 4["K;--"] test true sticky 4+4 replace k;--<K;-->x search 4 split ["k;--","x"]""")]
    [TestCase("[ab]xy(?=c)|q", ",i", "xyaxyc", """exec 2["axy"] test true sticky 2+3 replace xy<axy>c search 2 split ["xy","c"]""")]
    [TestCase("""[;\}]  (?=c)""", "u,v,iu,iv", "a;  b  }  c", """exec 7["}  "] test true sticky 7+3 replace a;  b  <}  >c search 7 split ["a;  b  ","c"]""")]
    public void ASearchTestsTheCharacterBeforeALiteral(string pattern, string flags, string input, string expected)
        => EverySearchShouldFind(pattern, flags, input, expected);

    // A run of 32 characters gets a faster reader, and gives characters back by the units that can follow it. Under iu and
    // iv that has to know every character that folds to a member, also when it is one of a surrogate pair or outside the
    // script of the class. The subject is a digit, forty times the unit, and the tail; the answers are Node 26's, as the
    // index of a match and the lengths of its groups. A lone surrogate is escaped: an attribute cannot hold one.
    [TestCase("[а-я]+ё!", "i,iu,iv", "п", "ё!", "exec 1:42 all 1:42 sticky 1:42 2:41 5:38 38:5 null")]
    [TestCase("[а-я]+ё!", "i,iu,iv", "П", "xё!", "exec null all  sticky null null null null null")]
    [TestCase("([а-яё]+)Ё!", "i,iu,iv", "ё", "!", "exec 1:41,39 all 1:41,39 sticky 1:41,39 2:40,38 5:37,35 38:4,2 null")]
    [TestCase(",?я+ё?!", "i,iu,iv", "Яя", "Ё!", "exec 1:82 all 1:82 sticky 1:82 2:81 5:78 38:45 41:42")]
    [TestCase("[а-я]+(?=ё)", "i,iu,iv", "п", "Ёx", "exec 1:40 all 1:40 sticky 1:40 2:39 5:36 38:3 null")]
    [TestCase("(я+)(я{3})$", "i,iu,iv", "яЯ", "", "exec 1:80,77,3 all 1:80,77,3 sticky 1:80,77,3 2:79,76,3 5:76,73,3 38:43,40,3 41:40,37,3")]
    [TestCase("я{2,35}я!", "i,iu,iv", "я", "!", "exec 5:37 all 5:37 sticky null null 5:37 38:4 null")]
    [TestCase("я{40}", "i,iu,iv", "я", "яя", "exec 1:40 all 1:40 sticky 1:40 2:40 null null null")]
    [TestCase("(?:[а-я]+[!?])+x", "i,iu,iv", "п", "!П?x", "exec 1:44 all 1:44 sticky 1:44 2:43 5:40 38:7 null")]
    [TestCase("[а-я]+[]|ё", "i,iu,iv", "п", "ё", "exec 41:1 all 41:1 sticky null null null null 41:1")]
    [TestCase("я+ё", ",u,v", "я", "яё", "exec 1:42 all 1:42 sticky 1:42 2:41 5:38 38:5 41:2")]
    [TestCase("([а-я]+)(ё|я!)", ",u,v", "я", "!", "exec 1:41,39,2 all 1:41,39,2 sticky 1:41,39,2 2:40,38,2 5:37,35,2 38:4,2,2 null")]
    [TestCase("[α-ω]+Σ1", "i,iu,iv", "σ", "ς1", "exec 1:42 all 1:42 sticky 1:42 2:41 5:38 38:5 null")]
    [TestCase("σ+x", "i,iu,iv", "Σσς", "x", "exec 1:121 all 1:121 sticky 1:121 2:120 5:117 38:84 41:81")]
    [TestCase("(ς+)Σ$", "i,iu,iv", "σς", "", "exec 1:80,79 all 1:80,79 sticky 1:80,79 2:79,78 5:76,75 38:43,42 41:40,39")]
    [TestCase("k+!", "iu,iv", "kK\u212A", "!", "exec 1:121 all 1:121 sticky 1:121 2:120 5:117 38:84 41:81")]
    [TestCase("k+!", "i", "kK\u212A", "k!", "exec 121:2 all 121:2 sticky null null null null null")]
    [TestCase("[a-z]+k!", "iu,iv", "p", "\u212A!", "exec 1:42 all 1:42 sticky 1:42 2:41 5:38 38:5 null")]
    [TestCase("[a-z]+k!", "i", "p", "\u212A!", "exec null all  sticky null null null null null")]
    [TestCase("[a-z]+!", "iu,iv", "k\u212Aſ", "!", "exec 1:121 all 1:121 sticky 1:121 2:120 5:117 38:84 41:81")]
    [TestCase("s+t", "iu,iv", "sSſ", "t", "exec 1:121 all 1:121 sticky 1:121 2:120 5:117 38:84 41:81")]
    [TestCase("s+t", "i", "sSſ", "st", "exec 121:2 all 121:2 sticky null null null null null")]
    [TestCase("[a-r]+s!", "iu,iv", "p", "ſ!", "exec 1:42 all 1:42 sticky 1:42 2:41 5:38 38:5 null")]
    [TestCase("""[\u017f]+t""", "iu,iv", "s", "t", "exec 1:41 all 1:41 sticky 1:41 2:40 5:37 38:4 null")]
    [TestCase("ß+!", "iu,iv", "ßẞ", "!", "exec 1:81 all 1:81 sticky 1:81 2:80 5:77 38:44 41:41")]
    [TestCase("ß+!", "i", "ßẞ", "ß!", "exec 81:2 all 81:2 sticky null null null null null")]
    [TestCase("[а-я]+ẞ!", "iu,iv", "п", "ß!", "exec 1:42 all 1:42 sticky 1:42 2:41 5:38 38:5 null")]
    [TestCase("i+!", "i,iu,iv", "iİ", "iı!", "exec null all  sticky null null null null null")]
    [TestCase("[^i]+!", "i,iu,iv", "İı", "I!", "exec null all  sticky null null null null null")]
    [TestCase("[а-я]+ı!", "i,iu,iv", "п", "i!", "exec null all  sticky null null null null null")]
    [TestCase("""\u{42f}+\u{1f600}""", "iu,iv", "я", "x😀", "exec null all  sticky null null null null null")]
    [TestCase("""\u{42f}+\u{1f600}""", "iu,iv", "я", "😀", "exec 1:42 all 1:42 sticky 1:42 2:41 5:38 38:5 null")]
    [TestCase("[𐐀-𐐧]+!", "iu,iv", "𐐨𐐀", "!", "exec 1:161 all 1:161 sticky 1:161 1:161 5:157 37:125 41:121")]
    [TestCase("([𐐀-𐐧]+)𐐨!", "iu,iv", "𐐀", "!", "exec 1:81,78 all 1:81,78 sticky 1:81,78 1:81,78 5:77,74 37:45,42 41:41,38")]
    [TestCase("𐐀+𐐨", "iu,iv", "𐐨", "x", "exec 1:80 all 1:80 sticky 1:80 1:80 5:76 37:44 41:40")]
    [TestCase("[^x]+😀!", "iu,iv", "a😀", "!", "exec 0:122 all 0:122 sticky 1:121 2:120 5:117 38:84 41:81")]
    [TestCase("""[^\d\u{1f601}]{2,}ÿ""", "iu,iv", "яa", "Ÿ", "exec 1:81 all 1:81 sticky 1:81 2:80 5:77 38:44 41:41")]
    [TestCase("""([^x]+)\ude00""", "u,v,iu,iv", "я", "😀", "exec null all  sticky null null null null null")]
    [TestCase("""([^x]+)\ud83d$""", "u,v,iu,iv", "я", """\ud83d""", "exec 0:42,41 all 0:42,41 sticky 1:41,40 2:40,39 5:37,36 38:4,3 null")]
    [TestCase("""([^x]+)\ude00""", "i", "я", "😀", "exec 0:43,42 all 0:43,42 sticky 1:42,41 2:41,40 5:38,37 38:5,4 41:2,1")]
    [TestCase("""[^\ud83d]+😀""", "iu,iv", "я", """\ud83d😀""", "exec null all  sticky null null null null null")]
    [TestCase("""[^\w\ud800\udc00]*ς\ud800\udc00""", "i", "ж", "Σ𐀀", "exec 1:43 all 1:43 sticky 1:43 2:42 5:39 38:6 41:3")]
    [TestCase("""(\p{L}+)\u{2028}""", "u,v,iu,iv", "二", "\u2028", "exec 1:41,40 all 1:41,40 sticky 1:41,40 2:40,39 5:37,36 38:4,3 null")]
    [TestCase("""(\p{L}+)\u{2028}""", "u,v,iu,iv", "二", "1\u2028", "exec null all  sticky null null null null null")]
    [TestCase("""\P{Lu}+Я""", "iu,iv", "1", "я", "exec 0:42 all 0:42 sticky 1:41 2:40 5:37 38:4 null")]
    [TestCase("""[\W]+k""", "iu,iv", "-", "\u212A", "exec 1:41 all 1:41 sticky 1:41 2:40 5:37 38:4 null")]
    public void ALongRunMatchesWhatAShortOneDoes(string pattern, string flags, string unit, string tail, string expected)
    {
        var engine = new Engine();
        engine.Execute("""
            function describe(pattern, flags, input) {
                var show = m => m === null ? 'null' : m.index + ':' + Array.from(m, x => x === undefined ? '-' : x.length).join();
                var sticky = new RegExp(pattern, flags + 'y');
                return 'exec ' + show(new RegExp(pattern, flags).exec(input)) +
                    ' all ' + Array.from(input.matchAll(new RegExp(pattern, flags + 'g'))).map(show).join(' ') +
                    ' sticky ' + [1, 2, 5, 38, 41].map(i => { sticky.lastIndex = i; return show(sticky.exec(input)); }).join(' ');
            }
            """);
        var input = "1" + string.Concat(Enumerable.Repeat(unit, 40)) + Regex.Unescape(tail);
        foreach (var each in flags.Split(','))
        {
            engine.Invoke("describe", pattern, each, input).AsString().Should().Be(expected, "of the flags '{0}'", each);
        }
    }

    // One pattern keeps the bitmaps of at most sixteen classes, so the last two of these are read without one.
    [Test]
    public void APatternWithManyLongRunsReadsEveryClass()
    {
        Evaluate("""
            var letters = Array.from({ length: 18 }, (_, i) => String.fromCharCode(0x430 + i));
            var pattern = new RegExp(letters.map(x => '[' + x + 'ё]+').join('-') + '!', 'iu');
            var input = letters.map(x => x.toUpperCase().repeat(40)).join('-');
            [pattern.test(input + '!'), pattern.test(input + '?'), pattern.exec('я' + input + '!').index].join()
            """).AsString().Should().Be("true,false,1");
    }

    // A repeat inside a repeat can divide the same text in very many ways. exec asks the automaton whether there is a match
    // before the backtracking engine looks for the groups.
    [TestCase("^(?:([a-z]+) ?)+$", ",i", "ab cd ef!", """exec null test false sticky  replace ab cd ef! search -1 split ["ab cd ef!"]""")]
    [TestCase("^(?:([a-z]+) ?)+$", ",i", "ab cd ef", """exec 0["ab cd ef","ef"] test true sticky 0+8 replace <ab cd ef> search 0 split ["","ef",""]""")]
    [TestCase("^((?:a|ab)+)(c|bcd)", ",i", "aabbcd", """exec 0["aabbcd","aab","bcd"] test true sticky 0+6 replace <aabbcd> search 0 split ["","aab","bcd",""]""")]
    [TestCase("^((?:a|ab)+)c", ",i", "aababd", """exec null test false sticky  replace aababd search -1 split ["aababd"]""")]
    [TestCase("^(?:(a+)|(a)b)+$", ",i", "aaabaab", """exec 0["aaabaab",null,"a"] test true sticky 0+7 replace <aaabaab> search 0 split ["",null,"a",""]""")]
    [TestCase("(?:(a+)b?)+c", ",i", "aabaac aab", """exec 0["aabaac","aa"] test true sticky 0+6,1+5,3+3,4+2 replace <aabaac> aab search 0 split ["","aa"," aab"]""")]
    [TestCase("""^(?:(\w+)\s*,?)+$""", ",i", "one, two,three", """exec null test false sticky  replace one, two,three search -1 split ["one, two,three"]""")]
    [TestCase("""^(?:(\w+)\s*,?)+$""", ",i", "one, two;three", """exec null test false sticky  replace one, two;three search -1 split ["one, two;three"]""")]
    [TestCase("^(?:(.)|(..))+;", ",i", "abc\u2028d;", "exec null test false sticky  replace abc\u2028d; search -1 split [\"abc\u2028d;\"]")]
    [TestCase("^(?:([^;]*);?)*x$", ",i", "жё;я;x", """exec 0["жё;я;x","я"] test true sticky 0+6 replace <жё;я;x> search 0 split ["","я",""]""")]
    [TestCase("^(?:(a*)b?)+$", ",i", "", """exec 0["",""] test true sticky 0+0 replace <> search 0 split []""")]
    [TestCase("^(?:([a-z]+) ?)+$", "m,im", "ab!\ncd ef", "exec 4[\"cd ef\",\"ef\"] test true sticky 4+5 replace ab!\n<cd ef> search 4 split [\"ab!\\n\",\"ef\",\"\"]")]
    public void GroupsOfANestedRepeatAreThoseOfTheFirstMatch(string pattern, string flags, string input, string expected)
        => EverySearchShouldFind(pattern, flags, input, expected);

    [TestCase("^(?:([a-z]+) ?)+$")]
    [TestCase("^(?:([a-z]+)[ ,]*)*$")]
    [TestCase("^((?:a|aa)+)$")]
    public void ExecOfANestedRepeatFailsWithoutTryingEveryDivision(string pattern)
    {
        var engine = CreateEngineForExhaustion();
        engine.SetValue("pattern", pattern);
        engine.Evaluate("new RegExp(pattern).exec('a'.repeat(200) + '!')").IsNull().Should().BeTrue();
    }
}
