#nullable enable

using Jint.Native;

namespace Jint.Tests.Runtime;

public class RegExpLastIndexTests
{
    [Theory]
    [InlineData("a", "")]
    [InlineData("a", "g")]
    [InlineData("a", "y")]
    [InlineData("(?:a(b)c)+", "")]
    [InlineData("(?:a(b)c)+", "g")]
    [InlineData("(?:a(b)c)+", "y")]
    public void TestUsesThePatternRecompiledDuringLastIndexCoercion(string pattern, string flags)
    {
        using var engine = new Engine();

        engine.Evaluate($$"""
            const r = new RegExp('{{pattern}}', '{{flags}}');
            r.lastIndex = { valueOf() { r.compile('b', 'g'); return 0; } };
            r.test('b');
            """).Should().Be(true);
    }

    [Theory]
    [InlineData("(?:a(b)c)+", "g", "abc")]
    [InlineData("(?:a(b)c)+", "y", "abc")]
    [InlineData("(?:a(b)c)+", "g", "z")]
    [InlineData("(?:a(b)c)+", "y", "z")]
    [InlineData("(?:)", "g", "a")]
    [InlineData("(?:)", "y", "a")]
    public void SearchPreservesTheThrowingLastIndexWrite(string pattern, string flags, string subject)
    {
        using var engine = new Engine();

        engine.Evaluate($$"""
            (() => {
                const r = new RegExp('{{pattern}}', '{{flags}}');
                Object.defineProperty(r, 'lastIndex', { writable: false });
                try { r[Symbol.search]('{{subject}}'); } catch (e) { return e.name; }
                return 'did not throw';
            })()
            """).Should().Be("TypeError");
    }

    [Theory]
    [InlineData("g", 0, "[true,0]")]
    [InlineData("y", 0, "[true,0]")]
    [InlineData("g", 1, "[true,1]")]
    [InlineData("y", 1, "[true,1]")]
    [InlineData("g", 9, "[false,0]")]
    [InlineData("y", 9, "[false,0]")]
    public void EmptyPatternTestWritesTheCoercedLastIndex(string flags, int start, string expected)
    {
        using var engine = new Engine();

        engine.Evaluate($$"""
            const r = /(?:)/{{flags}};
            r.lastIndex = { valueOf() { return {{start}}; } };
            JSON.stringify([r.test('a'), r.lastIndex]);
            """).Should().Be(expected);
    }

    [Theory]
    [InlineData("g")]
    [InlineData("y")]
    public void EmptyPatternTestPreservesTheThrowingLastIndexWrite(string flags)
    {
        using var engine = new Engine();

        engine.Evaluate($$"""
            (() => {
                const r = /(?:)/{{flags}};
                Object.defineProperty(r, 'lastIndex', {
                    value: { valueOf() { return 0; } }, writable: false
                });
                try { r.test('a'); } catch (e) { return e.name; }
                return 'did not throw';
            })()
            """).Should().Be("TypeError");
    }

    [Fact]
    public void EmptyPatternExecIncludesMatchIndices()
    {
        using var engine = new Engine();

        engine.Evaluate("JSON.stringify(/(?:)/d.exec('a').indices);")
            .Should().Be("[[0,0]]");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-regexpbuiltinexec since https://github.com/tc39/ecma262/pull/4111: under <c>u</c> and
    /// <c>v</c> a <c>lastIndex</c> inside a surrogate pair starts the match at the pair, which is where a sticky match has
    /// to begin. <c>test</c> has a lane of its own, which test262 does not reach.
    /// </summary>
    [Theory]
    [InlineData("/./uy", "[true,2,0,2]")]
    [InlineData("/./vy", "[true,2,0,2]")]
    [InlineData("/./gu", "[true,2,0,2]")]
    [InlineData("/./y", "[true,2,1,2]")]
    [InlineData("/a/uy", "[false,0,-1,0]")]
    public void ALastIndexInsideASurrogatePairStartsAtThePair(string regExp, string expected)
    {
        using var engine = new Engine();

        engine.Evaluate($$"""
            const r = {{regExp}};
            r.lastIndex = 1;
            const tested = r.test('\uD83D\uDE00');
            const afterTest = r.lastIndex;
            r.lastIndex = 1;
            const match = r.exec('\uD83D\uDE00');
            JSON.stringify([tested, afterTest, match ? match.index : -1, r.lastIndex]);
            """).Should().Be(expected);
    }

    /// <summary>
    /// A regexp of the host, <c>new JsRegExp(engine)</c>, gets its lastIndex while a member read may already have found
    /// the name on a prototype. The slot is no part of the property bag, so creating it has to move the version that the
    /// read compares.
    /// </summary>
    [Theory]
    [InlineData("r")]
    [InlineData("Object.create(r)")]
    public void AWarmedReadSeesTheSlotThatIsCreatedLater(string target)
    {
        using var engine = new Engine();
        engine.SetValue("r", new JsRegExp(engine));

        engine.Evaluate($$"""
            Object.prototype.lastIndex = 'inherited';
            var target = {{target}}, seen = [];
            for (var i = 0; i < 4; i++) {
                if (i === 2) { Object.defineProperty(r, 'lastIndex', { value: 7, writable: true }); }
                seen.push(target.lastIndex);
            }
            seen.join(',');
            """).Should().Be("inherited,inherited,7,7");
    }

    /// <summary>
    /// A slot that was created configurable can become an accessor, which replaces the descriptor that a read through an
    /// inheriting object remembers.
    /// </summary>
    [Fact]
    public void AWarmedReadSeesTheSlotThatBecomesAnAccessor()
    {
        using var engine = new Engine();
        engine.SetValue("r", new JsRegExp(engine));

        engine.Evaluate("""
            Object.defineProperty(r, 'lastIndex', { value: 7, configurable: true });
            var target = Object.create(r), seen = [];
            for (var i = 0; i < 4; i++) {
                if (i === 2) { Object.defineProperty(r, 'lastIndex', { get: function () { return 'accessor'; } }); }
                seen.push(target.lastIndex);
            }
            seen.join(',');
            """).Should().Be("7,7,accessor,accessor");
    }

    /// <summary>
    /// A slot that an assignment created is configurable, so <c>delete</c> takes it away, also for a warmed read.
    /// https://tc39.es/ecma262/#sec-ordinarydelete
    /// </summary>
    [Theory]
    [InlineData("r")]
    [InlineData("Object.create(r)")]
    public void ADeletedSlotIsGone(string target)
    {
        using var engine = new Engine();
        engine.SetValue("r", new JsRegExp(engine));

        engine.Evaluate($$"""
            r.lastIndex = 7;
            var target = {{target}}, seen = [];
            for (var i = 0; i < 4; i++) {
                if (i === 2) { seen.push(delete r.lastIndex, 'lastIndex' in r, Object.keys(r).length); }
                seen.push(String(target.lastIndex));
            }
            r.lastIndex = 8;
            seen.push(target.lastIndex);
            seen.join(',');
            """).Should().Be("7,7,true,false,0,undefined,undefined,8");
    }

    [Fact]
    public void TheSlotOfAnOrdinaryRegExpCannotBeDeleted()
    {
        using var engine = new Engine();
        engine.Evaluate("var r = /a/g; r.lastIndex = 2; [delete r.lastIndex, r.lastIndex].join(',')").Should().Be("false,2");
    }

    /// <summary>
    /// Matching writes the value of the slot and never replaces the slot, so it does not reach the code that moves the
    /// version, and a read of a regexp in a matching loop stays cached.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("g")]
    [InlineData("y")]
    [InlineData("gy")]
    public void MatchingAndAssigningDoNotMoveTheVersion(string flags)
    {
        using var engine = new Engine();
        var regExp = (JsRegExp) engine.Evaluate($"var r = new RegExp('a', '{flags}'); r");
        var version = regExp._propertiesVersion;

        engine.Evaluate("""
            var s = 'aabaa', all = r.flags.indexOf('g') >= 0, writes = 0;
            for (var i = 0; i < 6; i++) { r.exec(s); writes += r.lastIndex; }
            for (var i = 0; i < 6; i++) { r.test(s); writes += r.lastIndex; }
            r.lastIndex = 1;
            s.match(r); s.search(r); s.split(r); s.replace(r, 'x'); s.replace(r, function () { return 'x'; });
            if (all) { s.replaceAll(r, 'x'); Array.from(s.matchAll(r)); }
            r.lastIndex = 0;
            r.compile('b', r.flags);
            writes > 0;
            """).Should().Be(flags.Length > 0);

        regExp._propertiesVersion.Should().Be(version);
    }
}
