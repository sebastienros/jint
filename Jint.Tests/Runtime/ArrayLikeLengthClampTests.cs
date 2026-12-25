#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// Every array-like algorithm starts with <see href="https://tc39.es/ecma262/#sec-lengthofarraylike">
/// LengthOfArrayLike</see>, which is <i>ToLength(Get(O, "length"))</i>, and
/// <see href="https://tc39.es/ecma262/#sec-tolength">ToLength</see> clamps into <c>[0, 2^53-1]</c>. It never
/// truncates and it never wraps.
/// <para>
/// Jint carried that value in two widths and only the <c>ulong</c> one clamped: the <c>uint</c> overload cast
/// the <c>double</c> straight across. An out-of-range <c>double</c>-to-integer conversion <em>saturates</em>
/// on .NET but is <em>unspecified</em> on .NET Framework, where it keeps the low 32 bits — so a
/// <c>length</c> of 2^53 read as 4294967295 on net10.0 and as 0 on net472, from the same script. These tests
/// therefore pin one answer for both target frameworks; a row that disagrees between them is the bug.
/// </para>
/// </summary>
public class ArrayLikeLengthClampTests
{
    private readonly Engine _engine = new();

    private string Run(string body) => _engine.Evaluate("(function () {" + body + "})()").ToString();

    /// <summary>
    /// The iterator's step 1.b is <i>LengthOfArrayLike</i> performed afresh on every <c>next()</c>
    /// (https://tc39.es/ecma262/#sec-createarrayiterator). A length above the index range is still a length,
    /// so index 0 is present and the first step yields it.
    /// </summary>
    [Theory]
    [InlineData("2147483648", "a")]           // 2^31
    [InlineData("4294967295", "a")]           // 2^32 - 1
    [InlineData("4294967296", "a")]           // 2^32     -- net472 kept the low 32 bits: 0
    [InlineData("8589934592", "a")]           // 2^33     -- likewise 0
    [InlineData("9007199254740991", "a")]     // 2^53 - 1 -- low 32 bits happen to be 0xFFFFFFFF
    [InlineData("9007199254740992", "a")]     // 2^53     -- likewise 0
    [InlineData("18446744073709551616", "a")] // 2^64
    [InlineData("Infinity", "a")]
    [InlineData("'9007199254740992'", "a")]   // a string above the range coerces, then clamps
    [InlineData("-1", "")]                    // ToLength clamps a negative to +0
    [InlineData("-Infinity", "")]
    [InlineData("NaN", "")]
    [InlineData("0", "")]
    public void TheArrayIteratorSeesTheClampedLength(string length, string expected)
    {
        var result = Run(
            "var o = {length: " + length + ", 0: 'a'};" +
            "var r = Array.prototype.values.call(o).next();" +
            "return r.done ? '' : r.value;");

        Assert.Equal(expected, result);
    }

    /// <summary>
    /// The same length through the for-of lane, which steps the iterator without materializing an
    /// IteratorResult. One step and out, so a huge length costs nothing.
    /// </summary>
    [Theory]
    [InlineData("4294967296", "a")]
    [InlineData("9007199254740992", "a")]
    [InlineData("Infinity", "a")]
    [InlineData("-1", "none")]
    public void TheForOfStepLaneSeesTheClampedLength(string length, string expected)
    {
        var result = Run(
            "var o = {length: " + length + ", 0: 'a'};" +
            "var seen = 'none';" +
            "for (var v of Array.prototype.values.call(o)) { seen = v; break; }" +
            "return seen;");

        Assert.Equal(expected, result);
    }

    /// <summary>
    /// Every <c>Array.prototype</c> generic below is specified over <i>LengthOfArrayLike</i>, so a length of
    /// 2^53 means element 0 is read. A truncated length of 0 makes each of them return early instead — the
    /// throwing accessor is how that early return is told apart from the read.
    /// </summary>
    [Theory]
    [InlineData("Array.prototype.forEach.call(o, function () {})")]
    [InlineData("Array.prototype.filter.call(o, function () { return true; })")]
    [InlineData("Array.prototype.reduce.call(o, function () {}, 0)")]
    [InlineData("Array.prototype.sort.call(o)")]
    [InlineData("Array.prototype.join.call(o)")]
    [InlineData("Array.prototype.toLocaleString.call(o)")]
    [InlineData("Array.prototype.shift.call(o)")]
    [InlineData("Array.prototype.flat.call(o)")]
    [InlineData("Array.prototype.flatMap.call(o, function (x) { return x; })")]
    [InlineData("String.raw({raw: o})")]
    public void AGenericReadsElementZeroForALengthAboveTheIndexRange(string call)
    {
        var result = Run(
            "var o = {get 0() { throw 'reached'; }, length: 9007199254740992};" +
            "try { " + call + "; return 'not-reached'; } catch (e) { return e; }");

        Assert.Equal("reached", result);
    }

    /// <summary>
    /// The same generics for a length of exactly 0, which must <em>not</em> read element 0. The pair with the
    /// theory above is what makes "the length was seen" and "the length was zero" distinguishable.
    /// </summary>
    [Theory]
    [InlineData("Array.prototype.forEach.call(o, function () {})")]
    [InlineData("Array.prototype.filter.call(o, function () { return true; })")]
    [InlineData("Array.prototype.reduce.call(o, function () {}, 0)")]
    [InlineData("Array.prototype.sort.call(o)")]
    [InlineData("Array.prototype.join.call(o)")]
    [InlineData("Array.prototype.toLocaleString.call(o)")]
    [InlineData("Array.prototype.shift.call(o)")]
    [InlineData("Array.prototype.flat.call(o)")]
    [InlineData("Array.prototype.flatMap.call(o, function (x) { return x; })")]
    [InlineData("String.raw({raw: o})")]
    public void AGenericDoesNotReadElementZeroForALengthOfZero(string call)
    {
        var result = Run(
            "var o = {get 0() { throw 'reached'; }, length: 0};" +
            "try { " + call + "; return 'not-reached'; } catch (e) { return e; }");

        Assert.Equal("not-reached", result);
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma262/#sec-array.from">Array.from</see> step 7.d hands the constructor
    /// the length as a Number, so a constructor receiver reads the clamped value back out exactly. This is
    /// the one place the specified value is observable without iterating it.
    /// </summary>
    [Theory]
    [InlineData("2147483648", "2147483648")]
    [InlineData("4294967295", "4294967295")]
    [InlineData("4294967296", "4294967296")]
    [InlineData("8589934592", "8589934592")]
    [InlineData("9007199254740991", "9007199254740991")]
    [InlineData("9007199254740992", "9007199254740991")]
    [InlineData("18446744073709551616", "9007199254740991")]
    [InlineData("Infinity", "9007199254740991")]
    [InlineData("'9007199254740992'", "9007199254740991")]
    [InlineData("-1", "0")]
    [InlineData("-Infinity", "0")]
    [InlineData("NaN", "0")]
    public void ArrayFromHandsTheConstructorTheClampedLength(string length, string expected)
    {
        var result = Run(
            "var seen;" +
            "function C(n) { seen = n; }" +
            "var o = {get 0() { throw 'stop'; }, length: " + length + "};" +
            "try { Array.from.call(C, o); } catch (e) { }" +
            "return String(seen);");

        Assert.Equal(expected, result);
    }

    /// <summary>
    /// The non-constructor branch is <i>ArrayCreate(len)</i>, whose step 1 is a RangeError for anything above
    /// 2^32-1 (https://tc39.es/ecma262/#sec-arraycreate). A narrowed length either lands inside that range
    /// and creates an array, or lands on 0 and creates an empty one.
    /// </summary>
    [Theory]
    [InlineData("4294967296")]
    [InlineData("9007199254740992")]
    [InlineData("Infinity")]
    public void ArrayFromRejectsALengthAboveTheArrayIndexRange(string length)
    {
        var result = Run(
            "var o = {get 0() { throw 'element-read'; }, length: " + length + "};" +
            "try { Array.from(o); return 'no-throw'; } catch (e) { return e instanceof RangeError ? 'RangeError' : String(e); }");

        Assert.Equal("RangeError", result);
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma262/#sec-settypedarrayfromarraylike">SetTypedArrayFromArrayLike</see>
    /// step 5 is <i>If srcLength + targetOffset &gt; targetLength, throw a RangeError</i>. A source length
    /// that truncated to 0 passes that test and silently copies nothing.
    /// </summary>
    [Theory]
    [InlineData("4294967296")]
    [InlineData("9007199254740992")]
    [InlineData("Infinity")]
    public void TypedArraySetRejectsASourceLengthAboveTheTargetLength(string length)
    {
        var result = Run(
            "var ta = new Uint8Array(4);" +
            "try { ta.set({length: " + length + "}); return 'no-throw'; } catch (e) { return e instanceof RangeError ? 'RangeError' : String(e); }");

        Assert.Equal("RangeError", result);
    }

    /// <summary>
    /// The <em>offset</em> half of the same step. It is a Number all the way down in the specification
    /// (step 6 is <i>If targetOffset is +infinity, throw a RangeError</i>, step 7 adds it to srcLength), and
    /// narrowing it to an <c>int</c> before either step is the same unspecified conversion the length had.
    /// </summary>
    [Theory]
    [InlineData("4294967296")]
    [InlineData("1e20")]
    [InlineData("9007199254740992")]
    [InlineData("Infinity")]
    public void TypedArraySetRejectsAnOffsetAboveTheTargetLength(string offset)
    {
        var result = Run(
            "var ta = new Uint8Array(4);" +
            "try { ta.set([1], " + offset + "); return 'no-throw:' + ta.join(','); } catch (e) { return e instanceof RangeError ? 'RangeError' : String(e); }");

        Assert.Equal("RangeError", result);
    }

    /// <summary>
    /// <see href="https://tc39.es/ecma262/#sec-arrayspeciescreate">ArraySpeciesCreate</see> passes the length
    /// it was given straight to the <c>@@species</c> constructor; the <c>RangeError</c> for a length above
    /// 2^32-1 is a step of <see href="https://tc39.es/ecma262/#sec-arraycreate">ArrayCreate</see>, which runs
    /// only when nothing answered for <c>@@species</c>. <c>map</c> and <c>slice</c> raised it themselves,
    /// before the species constructor was called at all.
    /// </summary>
    [Theory]
    [InlineData("Array.prototype.map.call(proxy, function () { })")]
    [InlineData("Array.prototype.slice.call(proxy, 0)")]
    public void ASpeciesConstructorIsCalledWithTheLengthToLengthProduced(string call)
    {
        var result = Run(
            "var seen = 'not called';" +
            "var proxy = new Proxy([], { get: function (target, property) {" +
            "    if (property === 'length') return Infinity;" +
            "    if (property !== 'constructor') return undefined;" +
            "    function fake(length) { seen = length; throw 'invoked'; }" +
            "    fake[Symbol.species] = fake;" +
            "    return fake;" +
            "} });" +
            "try { " + call + "; } catch (e) { return e + '|' + seen; }" +
            "return 'no-throw|' + seen;");

        // 9007199254740991 is Number.MAX_SAFE_INTEGER, which is ToLength(Infinity). The constructor throws
        // rather than return, which is what stops the 2^53-1 element walk that would otherwise follow it.
        Assert.Equal("invoked|9007199254740991", result);
    }

    /// <summary>
    /// The length check was also in the wrong place in <c>map</c>'s step order: step 3 rejects a callback
    /// that is not callable, and step 4 is the create. A <c>RangeError</c> raised before step 3 answered the
    /// wrong complaint.
    /// </summary>
    [Theory]
    [InlineData("Infinity")]
    [InlineData("5e9")]
    public void MapRejectsANonCallableCallbackBeforeItCreatesAnything(string length)
    {
        var result = Run(
            "try { Array.prototype.map.call({ length: " + length + " }, 'not a function'); return 'no-throw'; }" +
            "catch (e) { return e instanceof TypeError ? 'TypeError' : e.constructor.name; }");

        Assert.Equal("TypeError", result);
    }

    /// <summary>
    /// The other half of the same rule: with no <c>@@species</c> to answer, ArraySpeciesCreate does reach
    /// ArrayCreate and the <c>RangeError</c> is raised there, exactly as before.
    /// </summary>
    [Theory]
    [InlineData("Array.prototype.map.call({ length: LEN }, function () { })", "Infinity")]
    [InlineData("Array.prototype.map.call({ length: LEN }, function () { })", "5e9")]
    [InlineData("Array.prototype.map.call({ length: LEN }, function () { })", "4294967296")]
    [InlineData("Array.prototype.slice.call({ length: LEN })", "Infinity")]
    [InlineData("Array.prototype.slice.call({ length: LEN })", "5e9")]
    [InlineData("Array.prototype.slice.call({ length: LEN })", "4294967296")]
    public void AnOrdinaryArrayLikeTooLongToCreateStillRaisesRangeError(string call, string length)
    {
        var result = Run(
            "try { " + call.Replace("LEN", length) + "; return 'no-throw'; }" +
            "catch (e) { return e instanceof RangeError ? 'RangeError' : String(e); }");

        Assert.Equal("RangeError", result);
    }

    /// <summary>
    /// <c>Array.prototype.at</c> touches one index, so it is cheap at any length. It read the length into 32 bits
    /// (sebastienros/jint#4988). Index -1 is the last element, at length - 1.
    /// </summary>
    [Theory]
    [InlineData("4294967296", "4294967295")]
    [InlineData("4294967298", "4294967297")]
    [InlineData("9007199254740991", "9007199254740990")]
    [InlineData("9007199254740992", "9007199254740990")]
    [InlineData("Infinity", "9007199254740990")]
    public void AtReadsTheLastElementOfAnArrayLikeAboveTheIndexRange(string length, string last)
    {
        var result = Run(
            "var o = {length: " + length + ", 0: 'zero', 1: 'one', '" + last + "': 'last'};" +
            "var at = function (index) { return Array.prototype.at.call(o, index); };" +
            "return [at(-1), at(" + last + "), at(0), at(1), at(-" + last + "), at(-" + last + " - 1), at(-" + last + " - 2), at(" + last + " + 1)].join();");

        // The two indexes that count from the end land on 1 and on 0, and the two after them are out of range.
        Assert.Equal("last,last,zero,one,one,zero,,", result);
    }

    [Theory]
    [InlineData("-5")]
    [InlineData("NaN")]
    [InlineData("-Infinity")]
    [InlineData("0")]
    [InlineData("undefined")]
    public void AtReadsNothingForALengthThatClampsToZero(string length)
    {
        var result = Run(
            "var o = {length: " + length + ", get 0() { throw 'read'; }, get '-1'() { throw 'read'; }};" +
            "return [Array.prototype.at.call(o, 0), Array.prototype.at.call(o, -1)].join();");

        Assert.Equal(",", result);
    }

    /// <summary>
    /// The length of a typed array is <i>Get(O, "length")</i> as well: an own property shadows the prototype's accessor.
    /// <c>at</c> asked the buffer instead, where every other generic read the property (sebastienros/jint#4988).
    /// </summary>
    [Theory]
    [InlineData("2", "20,,10,")]
    [InlineData("4294967298", ",,10,")]
    [InlineData("0", ",,,")]
    public void AtReadsTheOwnLengthOfATypedArray(string length, string expected)
    {
        var result = Run(
            "var b = new Uint8Array([10, 20, 30, 40]);" +
            "Object.defineProperty(b, 'length', { value: " + length + " });" +
            "var at = function (index) { return Array.prototype.at.call(b, index); };" +
            "return [at(-1), at(" + length + " - 1 + 1), at(0), at(-5)].join();");

        Assert.Equal(expected, result);
    }

    /// <summary>
    /// A typed array has no element at an index past 2^32, which its own length lets a generic reach: a read answers
    /// <c>undefined</c>, and a write converts the value and stores nothing. The index wrapped to one of the first elements.
    /// </summary>
    [Theory]
    [InlineData("Array.prototype.fill.call(b, value, 4294967296)", "10,20,30,40|2")]
    [InlineData("Array.prototype.includes.call(b, 10, 4294967296)", "10,20,30,40|0|false")]
    public void AnIndexPastTheRangeOfATypedArrayReachesNoElement(string call, string expected)
    {
        var result = Run(
            "var b = new Uint8Array([10, 20, 30, 40]), conversions = 0;" +
            "var value = { valueOf: function () { conversions++; return 9; } };" +
            "Object.defineProperty(b, 'length', { value: 4294967298 });" +
            "var answer = " + call + ";" +
            "var elements = [b[0], b[1], b[2], b[3]].join() + '|' + conversions;" +
            "return answer === b ? elements : elements + '|' + answer;");

        Assert.Equal(expected, result);
    }

    /// <summary>
    /// From 2^32 - 1 on a property of an array is no element (https://tc39.es/ecma262/#array-index), and splice reaches
    /// one before the new length is refused: it moves the hole at 2^32 - 2 to 2^32 + 1, which deletes the ordinary
    /// property of that name. The index wrapped to element 1.
    /// </summary>
    [Theory]
    [InlineData("var a = ['a', 'b', 'c', 'd'];", "RangeError|0,1,2,3,4294967294,4294967295,4294967296")]
    [InlineData("var a = []; a[1] = 'b'; a[4294967290] = 's';", "RangeError|1,4294967290,4294967294,4294967295,4294967296")]
    [InlineData("var a = ['a', 'b']; Object.defineProperty(a, 4294967297, { value: 'p', enumerable: true });", "TypeError|0,1,4294967297")]
    public void ADeletePastTheIndexRangeOfAnArrayRemovesTheOrdinaryProperty(string create, string expected)
    {
        var result = Run(
            create +
            "a.length = 4294967295;" +
            "if (!(4294967297 in a)) a[4294967297] = 'p';" +
            "try { a.splice(4294967294, 0, 'x', 'y', 'z'); return 'no throw'; }" +
            "catch (e) { return e.name + '|' + Object.keys(a).join(); }");

        Assert.Equal(expected, result);
    }

    [Fact]
    public void AtFollowsALengthTrackingTypedArray()
    {
        var result = Run(
            "var buffer = new ArrayBuffer(4, { maxByteLength: 8 });" +
            "var b = new Uint8Array(buffer), fixed = new Uint8Array(buffer, 2, 2);" +
            "var at = function (o, index) { return String(Array.prototype.at.call(o, index)); };" +
            "b[3] = 9; var seen = [at(b, -1), at(fixed, -1)];" +
            "buffer.resize(8); b[7] = 7; seen.push(at(b, -1), at(fixed, -1));" +
            "buffer.resize(2); seen.push(at(b, -1), at(fixed, -1), at(fixed, 0));" +
            "seen.push(at(b, { valueOf: function () { buffer.resize(1); return -1; } }));" +
            "buffer.transfer(); seen.push(at(b, 0));" +
            "return seen.join();");

        Assert.Equal("9,9,7,9,0,undefined,undefined,undefined,undefined", result);
    }

    [Theory]
    [InlineData("['a', 'b', 'c']")]
    [InlineData("Object.freeze(['a', 'b', 'c'])")]
    [InlineData("{ length: 3, 0: 'a', 1: 'b', 2: 'c' }")]
    [InlineData("new Proxy(['a', 'b', 'c'], {})")]
    [InlineData("'abc'")]
    public void AtTakesEveryIndexTheSpecificationDoes(string receiver)
    {
        var result = Run(
            "var o = " + receiver + ";" +
            "return [Infinity, -Infinity, NaN, -0, -0.5, 1.9, -1.9, '1', undefined, 1e20, -1e20, 4294967296, -4294967295, 3, -3, -4]" +
            ".map(function (index) { return Array.prototype.at.call(o, index); }).join();");

        Assert.Equal(",,a,a,a,b,c,b,a,,,,,,a,", result);
    }

    /// <summary>
    /// The five built-ins that take one relative index agree on which element it names: a negative one counts from the
    /// end, and one outside the range is undefined for <c>at</c> and a RangeError for <c>with</c>.
    /// </summary>
    [Theory]
    [InlineData("function (i) { return ['a', 'b', 'c'].at(i); }", ",,a,a,a,b,c,b,a,,,,,,a,")]
    [InlineData("function (i) { return 'abc'.at(i); }", ",,a,a,a,b,c,b,a,,,,,,a,")]
    [InlineData("function (i) { return new Uint8Array([1, 2, 3]).at(i); }", ",,1,1,1,2,3,2,1,,,,,,1,")]
    [InlineData("function (i) { return replaced(['a', 'b', 'c'].with(i, 'X'), 'X'); }", "R,R,0,0,0,1,2,1,0,R,R,R,R,R,0,R")]
    [InlineData("function (i) { return replaced(new Uint8Array([1, 2, 3]).with(i, 9), 9); }", "R,R,0,0,0,1,2,1,0,R,R,R,R,R,0,R")]
    public void EveryRelativeIndexResolvesAlike(string builtIn, string expected)
    {
        var result = Run(
            "function replaced(a, value) { return a.length === 3 ? a.indexOf(value) : 'length ' + a.length; }" +
            "var builtIn = " + builtIn + ";" +
            "return [Infinity, -Infinity, NaN, -0, -0.5, 1.9, -1.9, '1', undefined, 1e20, -1e20, 4294967296, -4294967295, 3, -3, -4]" +
            ".map(function (index) { try { return builtIn(index); } catch (e) { return e instanceof RangeError ? 'R' : String(e); } }).join();");

        Assert.Equal(expected, result);
    }

    /// <summary>ToObject, then the length, then the index, then one [[Get]] and no [[HasProperty]].</summary>
    [Fact]
    public void AtReadsTheLengthBeforeTheIndex()
    {
        Assert.Equal("string length,index,string 2,x", Run(
            "var log = [];" +
            "var o = new Proxy({ length: 3, 2: 'x' }, {" +
            "  get: function (t, k) { log.push(typeof k + ' ' + k); return t[k]; }," +
            "  has: function (t, k) { log.push('has ' + k); return k in t; } });" +
            "log.push(Array.prototype.at.call(o, { valueOf: function () { log.push('index'); return -1; } }));" +
            "return log.join();"));

        Assert.Equal("TypeError", Run("try { Array.prototype.at.call(null, { valueOf: function () { throw 'index'; } }); } catch (e) { return e.name; }"));
        Assert.Equal("length", Run("try { Array.prototype.at.call({ get length() { throw 'length'; } }, { valueOf: function () { throw 'index'; } }); } catch (e) { return e; }"));
        Assert.Equal("undefined", Run("var a = [1, 2, 3]; return String(a.at({ valueOf: function () { a.length = 1; return -1; } }));"));
        Assert.Equal("3", Run("var a = [1, 2, 3]; return String(a.at({ valueOf: function () { a.push(4); return -1; } }));"));
    }

    /// <summary>
    /// The nested array is flattened over its own <i>LengthOfArrayLike</i>
    /// (https://tc39.es/ecma262/#sec-flattenintoarray). At 2^32 a truncated length is 0 and nothing is asked for.
    /// </summary>
    [Theory]
    [InlineData("[nested].flat()")]
    [InlineData("[0].flatMap(function () { return nested; })")]
    [InlineData("Array.prototype.flat.call({ length: 1, 0: nested })")]
    [InlineData("withSpecies([nested]).flat()")]
    public void FlatAsksForElementZeroOfANestedArrayAboveTheIndexRange(string call)
    {
        var result = Run(
            "function withSpecies(a) { a.constructor = {}; a.constructor[Symbol.species] = function () { return []; }; return a; }" +
            "var nested = new Proxy([], {" +
            "  get: function (t, k) { return k === 'length' ? 4294967296 : t[k]; }," +
            "  has: function (t, k) { throw 'asked for ' + k; } });" +
            "try { return 'length ' + " + call + ".length; } catch (e) { return String(e); }");

        Assert.Equal("asked for 0", result);
    }

    /// <summary>
    /// The number of captures is the result's <i>LengthOfArrayLike</i> less one
    /// (https://tc39.es/ecma262/#sec-regexp.prototype-@@replace), and a script's own <c>exec</c> returns the result.
    /// </summary>
    [Theory]
    [InlineData("1", "[x]yz")]
    [InlineData("0", "[x]yz")]
    [InlineData("-3", "[x]yz")]
    [InlineData("2", "asked for 1")]
    [InlineData("2147483653", "asked for 1")] // 2^31 + 5 -- an int length went negative
    [InlineData("4294967297", "asked for 1")] // 2^32 + 1 -- 32 bits kept 1, so no capture
    [InlineData("Infinity", "asked for 1")]
    public void RegExpReplaceReadsTheCapturesTheResultsLengthCounts(string length, string expected)
    {
        var result = Run(
            "var r = /./; r.exec = function () { return { length: " + length + ", 0: 'x', index: 0, get 1() { throw 'asked for 1'; } }; };" +
            "try { return 'xyz'.replace(r, '[$&]'); } catch (e) { return String(e); }");

        Assert.Equal(expected, result);
    }

    [Fact]
    public void RegExpReplaceReadsTheOwnLengthOfATypedArrayResult()
    {
        var result = Run(
            "var b = new Uint8Array([10, 20, 30, 40]); b.index = 0; Object.defineProperty(b, 'length', { value: 2 });" +
            "var r = /./; r.exec = function () { return b; };" +
            "return 'xyz'.replace(r, function () { return Array.prototype.join.call(arguments, '|'); });");

        // "10" is two characters long, so the match covers "xy".
        Assert.Equal("10|20|0|xyzz", result);
    }

    /// <summary>
    /// <c>split</c> counts the captures as <c>replace</c> does, and its limit ends the loop that adds them. An
    /// <c>int</c> count kept the low 32 bits: 1 capture for a length of 2^32 + 2, and none for Infinity.
    /// </summary>
    [Theory]
    [InlineData("4294967298", "5", "[\"\",\"a\",\"b\",\"c\",null]")]
    [InlineData("Infinity", "3", "[\"\",\"a\",\"b\"]")]
    [InlineData("3", "undefined", "[\"\",\"a\",\"b\",\"yz\"]")]
    [InlineData("1", "undefined", "[\"\",\"yz\"]")]
    [InlineData("0", "undefined", "[\"\",\"yz\"]")]
    [InlineData("-5", "undefined", "[\"\",\"yz\"]")]
    public void RegExpSplitAddsTheCapturesTheResultsLengthCounts(string length, string limit, string expected)
    {
        var result = Run(
            "function Splitter() { this.exec = function () { this.lastIndex = 1; return { length: " + length + ", index: 0, 1: 'a', 2: 'b', 3: 'c' }; }; }" +
            "var r = /x/; r.constructor = {}; r.constructor[Symbol.species] = Splitter;" +
            "return JSON.stringify('xyz'.split(r, " + limit + "));");

        Assert.Equal(expected, result);
    }

    /// <summary>
    /// A capture count is script's to choose, so the loop that reads the captures checks the constraints as the one
    /// around it does. The getter is the test's own stop: without the check the loop would run on.
    /// </summary>
    [Theory]
    [InlineData("'xyz'.replace(r, '')")]
    [InlineData("'xyz'.split(r)")]
    public void ReadingTheCapturesChecksTheConstraints(string call)
    {
        var constraint = new CountingConstraint();
        var engine = new Engine(options => options.Constraint(constraint));
        var script = """
            var r = /./, result = { index: 0, 0: 'x', length: LENGTH };
            Object.defineProperty(result, LENGTH - 1, { get: function () { throw 'stop'; } });
            r.exec = function () { this.lastIndex = 1; return result; };
            r.constructor = {}; r.constructor[Symbol.species] = function () { return r; };
            try { CALL; } catch (e) { e; }
            """.Replace("CALL", call);

        engine.Evaluate(script.Replace("LENGTH", "3")).AsString().Should().Be("stop");
        var baseline = constraint.Count;

        constraint.Count = 0;
        engine.Evaluate(script.Replace("LENGTH", "30001")).AsString().Should().Be("stop");

        (constraint.Count - baseline).Should().BeGreaterThanOrEqualTo(2);
    }

    private sealed class CountingConstraint : Constraint
    {
        public int Count;

        public override void Check() => Count++;

        public override void Reset()
        {
        }
    }

    /// <summary>
    /// The methods that take a predicate read the length of an array-like as every other one does: what is not a number, or
    /// is below 1, leaves nothing to visit.
    /// </summary>
    [Theory]
    [InlineData("find")]
    [InlineData("findIndex")]
    [InlineData("findLast")]
    [InlineData("findLastIndex")]
    [InlineData("some")]
    [InlineData("every")]
    public void APredicateIsNotCalledForALengthThatIsNotANumber(string method)
    {
        foreach (var length in new[] { "NaN", "undefined", "'x'", "-1", "-Infinity", "0.9" })
        {
            var result = Run(
                "try { Array.prototype." + method + ".call({ length: " + length + ", 0: 'a' }, function (v, i) { throw 'called at ' + i; }); return 'not called'; }" +
                "catch (e) { return String(e); }");

            result.Should().Be("not called", "for {0}", length);
        }
    }

    /// <summary>
    /// The array-like branch of <see href="https://tc39.es/ecma262/#sec-%typedarray%.from">%TypedArray%.from</see>
    /// hands the constructor the clamped length.
    /// </summary>
    [Theory]
    [InlineData("4294967295", "4294967295")]
    [InlineData("4294967296", "4294967296")]
    [InlineData("4294967297", "4294967297")]
    [InlineData("Infinity", "9007199254740991")]
    [InlineData("-1", "0")]
    public void TypedArrayFromHandsTheConstructorTheClampedLength(string length, string expected)
    {
        var result = Run(
            "function C(n) { throw String(n); }" +
            "try { return 'no throw ' + Uint8Array.from.call(C, { length: " + length + " }); } catch (e) { return String(e); }");

        Assert.Equal(expected, result);
    }

    [Fact]
    public void TypedArrayFromReadsTheOwnLengthOfATypedArray()
    {
        var result = Run(
            "var b = new Uint8Array([10, 20, 30, 40]);" +
            "Object.defineProperty(b, 'length', { value: 2 });" +
            "Object.defineProperty(b, Symbol.iterator, { value: undefined });" +
            "return Uint8Array.from(b).join();");

        Assert.Equal("10,20", result);
    }

    /// <summary>
    /// The property list of a replacer array is read over its <i>LengthOfArrayLike</i>
    /// (https://tc39.es/ecma262/#sec-json.stringify step 5.b.ii).
    /// </summary>
    [Theory]
    [InlineData("4294967296", "asked for 0")]
    [InlineData("Infinity", "asked for 0")]
    [InlineData("1", "asked for 0")]
    [InlineData("0", "{}")]
    [InlineData("-1", "{}")]
    public void JsonStringifyReadsTheReplacerArrayOverItsClampedLength(string length, string expected)
    {
        var result = Run(
            "var replacer = new Proxy([], { get: function (t, k) { if (k === 'length') return " + length + "; throw 'asked for ' + k; } });" +
            "try { return JSON.stringify({ a: 1 }, replacer); } catch (e) { return String(e); }");

        Assert.Equal(expected, result);
    }
}
