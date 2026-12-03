namespace Jint.Tests.Runtime;

/// <summary>
/// The Array.prototype methods whose algorithm reads every index from <c>0</c> to <c>length - 1</c> with a plain
/// <c>Get</c>, holes included, must not ask <c>HasProperty</c> first, and must read <c>length</c> once. A Proxy
/// receiver, or a Proxy on a holey array's prototype chain, is the only way a script can tell the difference:
/// https://tc39.es/ecma262/#sec-findviapredicate (behind <c>find</c>, <c>findIndex</c>, <c>findLast</c> and
/// <c>findLastIndex</c>), https://tc39.es/ecma262/#sec-array.prototype.tolocalestring,
/// https://tc39.es/ecma262/#sec-array.prototype.tosorted with
/// https://tc39.es/ecma262/#sec-sortindexedproperties in its read-through-holes mode, and the methods that already
/// did this right (<c>join</c>, <c>toReversed</c>, <c>toSpliced</c>, <c>with</c>, <c>at</c>, <c>includes</c>), kept
/// here so that nobody trades them for the skip-holes helper. <c>indexOf</c> and <c>lastIndexOf</c> are the contrast:
/// they ask <c>HasProperty</c> first by specification. Every expected string is Node's answer to the same script.
/// </summary>
public class ArrayReadThroughHolesTests
{
    private const string ProxyReceiver = """
        var log = [];
        var a = new Proxy([5, 6], {
            get(t, k, r) { log.push("get " + String(k)); return Reflect.get(t, k, r); },
            has(t, k) { log.push("has " + String(k)); return Reflect.has(t, k); }
        });
        """;

    [Theory]
    [InlineData("find", "function () { return false; }", "get length, get 0, get 1")]
    [InlineData("findIndex", "function () { return false; }", "get length, get 0, get 1")]
    [InlineData("findLast", "function () { return false; }", "get length, get 1, get 0")]
    [InlineData("findLastIndex", "function () { return false; }", "get length, get 1, get 0")]
    [InlineData("toLocaleString", "", "get length, get 0, get 1")]
    [InlineData("toSorted", "", "get length, get 0, get 1")]
    [InlineData("toReversed", "", "get length, get 1, get 0")]
    [InlineData("toSpliced", "0, 1", "get length, get 1")]
    [InlineData("with", "0, 1", "get length, get 1")]
    [InlineData("join", "", "get length, get 0, get 1")]
    [InlineData("at", "0", "get length, get 0")]
    [InlineData("includes", "5", "get length, get 0")]
    // The skip-holes methods keep asking, as the specification says.
    [InlineData("some", "function () { return false; }", "get length, has 0, get 0, has 1, get 1")]
    [InlineData("indexOf", "5", "get length, has 0, get 0")]
    [InlineData("lastIndexOf", "5", "get length, has 1, get 1, has 0, get 0")]
    public void AProxyReceiverIsAskedForEachIndexTheWayTheAlgorithmSays(string method, string arguments, string expected)
    {
        var engine = new Engine();
        var log = engine.Evaluate(ProxyReceiver + $"""
            Array.prototype.{method}.call(a{(arguments.Length == 0 ? "" : ", " + arguments)});
            log.join(", ");
            """).AsString();

        log.Should().Be(expected);
    }

    /// <summary>
    /// The same read-through, on an array whose hole continues on a Proxy prototype: <c>[[Get]]</c> alone, with the
    /// array as the receiver, and no <c>has</c> trap.
    /// <c>find</c> and <c>findLast</c> are not covered here on 4.x: its array lane reads a hole without asking a Proxy
    /// prototype at all, which is a separate gap that main closed elsewhere.
    /// </summary>
    [Theory]
    [InlineData("toLocaleString", "", "get 1 (arr) => 1,P,3")]
    [InlineData("toSorted", "", "get 1 (arr) => 1,3,P")]
    [InlineData("toReversed", "", "get 1 (arr) => 3,P,1")]
    [InlineData("toSpliced", "0, 0", "get 1 (arr) => 1,P,3")]
    [InlineData("with", "0, 9", "get 1 (arr) => 9,P,3")]
    [InlineData("at", "1", "get 1 (arr) => P")]
    [InlineData("includes", "'P'", "get 1 (arr) => true")]
    public void AHoleOnAProxyPrototypeIsReadWithGetAlone(string method, string arguments, string expected)
    {
        var engine = new Engine();
        var result = engine.Evaluate($$"""
            var log = [];
            var arr = [1, , 3];
            var proxy = new Proxy(Array.prototype, {
                get(t, k, r) { log.push("get " + String(k) + (r === arr ? " (arr)" : " (other)")); return k === "1" ? "P" : Reflect.get(t, k, r); },
                has(t, k) { log.push("has " + String(k)); return Reflect.has(t, k); }
            });
            Object.setPrototypeOf(arr, proxy);
            var f = Array.prototype.{{method}};
            log.length = 0;
            var r = f.call(arr{{(arguments.Length == 0 ? "" : ", " + arguments)}});
            log.join(", ") + " => " + String(r);
            """).AsString();

        result.Should().Be(expected);
    }

    /// <summary>
    /// SortIndexedProperties in read-through-holes mode reads a hole as <c>undefined</c> and keeps it, so the result
    /// has no holes and its <c>undefined</c> values sort last.
    /// </summary>
    [Fact]
    public void ToSortedKeepsHolesAsUndefinedAtTheEnd()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var h = [3, , 1, undefined, 2];
            var s = h.toSorted();
            [s.length, 1 in s, 3 in s, 4 in s, s[3] === undefined, s[4] === undefined, s.slice(0, 3).join()].join("|");
            """).AsString();

        result.Should().Be("5|true|true|true|true|true|1,2,3");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-sortcompare step 3-4: <c>undefined</c> sorts last without the comparator being
    /// asked, so a hole read as <c>undefined</c> never reaches it. (The order of the calls themselves is the
    /// engine's to choose.)
    /// </summary>
    [Fact]
    public void ToSortedWithAComparatorNeverHandsItAHole()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var seenUndefined = false;
            var s = [2, , 1].toSorted(function (x, y) { if (x === undefined || y === undefined) seenUndefined = true; return x - y; });
            s.length + ":" + s[0] + s[1] + String(s[2]) + ":" + seenUndefined;
            """).AsString();

        result.Should().Be("3:12undefined:false");
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-array.prototype.tosorted step 3 reads <c>length</c> once; SortIndexedProperties
    /// takes it as an argument and reads none.
    /// </summary>
    [Fact]
    public void ToSortedReadsLengthOnce()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var count = 0;
            var o = { 0: 3, 1: 1, 2: 2, get length() { count++; return 3; } };
            var s = Array.prototype.toSorted.call(o);
            s.join() + ":" + count;
            """).AsString();

        result.Should().Be("1,2,3:1");
    }

    [Fact]
    public void ToSortedOnAnArrayLikeWithHolesReadsLengthOnce()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var count = 0;
            var o = { 0: 3, 2: 2, get length() { count++; return 3; } };
            var s = Array.prototype.toSorted.call(o);
            s.length + ":" + s[0] + s[1] + String(s[2]) + ":" + (2 in s) + ":" + count;
            """).AsString();

        result.Should().Be("3:23undefined:true:1");
    }

    /// <summary>
    /// A plain array-like, not a Proxy: the read of an absent index is a <c>Get</c> that reaches a getter on the
    /// prototype chain, which a <c>HasProperty</c> question would have skipped past without running it.
    /// </summary>
    [Fact]
    public void FindReadsAnIndexOnlyAGetterOnTheChainAnswers()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            var o = Object.create({ get 1() { return "G"; } });
            o.length = 2; o[0] = "a";
            var seen = [];
            Array.prototype.find.call(o, function (v) { seen.push(v); });
            Array.prototype.findLast.call(o, function (v) { seen.push(v); });
            seen.join();
            """).AsString();

        result.Should().Be("a,G,G,a");
    }
}
