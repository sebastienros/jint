#nullable enable

using System.Text.RegularExpressions;

namespace Jint.Tests.Runtime;

/// <summary>
/// What a script can observe of a RegExp's <c>lastIndex</c> through the built-in lanes - <c>test</c>, <c>exec</c>,
/// <c>@@match</c>, <c>@@replace</c>, <c>@@search</c>, <c>@@split</c> and <c>@@matchAll</c> - which read and write the
/// property through the regexp's own slot rather than through a generic <c>[[Get]]</c> and <c>[[Set]]</c>.
/// <para>
/// <c>lastIndex</c> is an own, non-configurable data property of every RegExp, so the slot is the property: only its
/// value and its writability ever change (<c>Object.defineProperty</c>, <c>Object.freeze</c>). Each expectation here is
/// what V8 answers, checked in Node, and none of them may move when a lane stops going through the generic path.
/// https://tc39.es/ecma262/#sec-regexpbuiltinexec
/// </para>
/// </summary>
public class RegExpLastIndexSlotTests
{
    private const string Writable = "Object.defineProperty(r, 'lastIndex', { writable: false });";
    private const string Frozen = "Object.freeze(r);";

    // The lane's expression, whether it writes lastIndex on a global or a sticky regexp, and the flags it applies to.
    // `split` and `matchAll` run a fresh regexp the species constructor made, so the receiver's own lastIndex is
    // never written; `replaceAll` and `matchAll` refuse a regexp without the g flag.
    private static readonly (string Expression, bool Writes, string[] Flags)[] Lanes =
    [
        ("r.exec('a')", true, ["g", "y", "gy", ""]),
        ("r.exec('b')", true, ["g", "y", "gy", ""]),
        ("r.test('a')", true, ["g", "y", "gy", ""]),
        ("r.test('b')", true, ["g", "y", "gy", ""]),
        ("'a'.match(r)", true, ["g", "y", "gy", ""]),
        ("'a'.replace(r, 'x')", true, ["g", "y", "gy", ""]),
        ("'a'.replace(r, '[$&]')", true, ["g", "y", "gy", ""]),
        ("'a'.replace(r, () => 'x')", true, ["g", "y", "gy", ""]),
        ("'a'.search(r)", true, ["g", "y", "gy", ""]),
        ("r[Symbol.match]('a')", true, ["g", "y", "gy", ""]),
        ("r[Symbol.replace]('a', 'x')", true, ["g", "y", "gy", ""]),
        ("'a,a'.split(r)", false, ["g", "y", "gy", ""]),
        ("[...'aa'.matchAll(r)]", false, ["g", "gy"]),
        ("'aa'.replaceAll(r, 'x')", true, ["g", "gy"]),
    ];

    public static TestCases<string, string, string, string> NonWritableCases()
    {
        var cases = new TestCases<string, string, string, string>();
        foreach (var (expression, writes, flagSets) in Lanes)
        {
            foreach (var flags in flagSets)
            {
                var stateful = flags.Length > 0;
                var expected = stateful && writes ? "TypeError" : "ok";
                cases.Add(expression, flags, Writable, expected);
                cases.Add(expression, flags, Frozen, expected);
            }
        }

        return cases;
    }

    /// <summary>
    /// A global or sticky regexp writes lastIndex on every match and every failure, and a non-writable property
    /// makes that write a <c>TypeError</c>; a regexp that is neither never writes it, so nothing is raised.
    /// </summary>
    [TestCaseSource(nameof(NonWritableCases))]
    public void ANonWritableLastIndexRaisesWhereAWriteIsSpecifiedAndOnlyThere(string lane, string flags, string freeze, string expected)
    {
        using var engine = new Engine();

        engine.Evaluate($$"""
            (() => {
                const r = new RegExp('a', '{{flags}}');
                {{freeze}}
                try { {{lane}}; } catch (e) { return e.name; }
                return 'ok';
            })()
            """).Should().Be(expected);
    }

    /// <summary>
    /// The write that resets a global or sticky regexp whose lastIndex is past the end of the subject is a write
    /// like any other, and fails the same way; a regexp that never writes just reports the failure.
    /// </summary>
    [TestCase("g", """["TypeError","TypeError",9]""")]
    [TestCase("y", """["TypeError","TypeError",9]""")]
    [TestCase("", """["ok","ok",9]""")]
    public void ANonWritableLastIndexPastTheEndOfTheSubjectRaisesOnlyWhereItWrites(string flags, string expected)
    {
        using var engine = new Engine();

        engine.Evaluate($$"""
            (() => {
                const r = new RegExp('a', '{{flags}}');
                Object.defineProperty(r, 'lastIndex', { value: 9, writable: false });
                const name = f => { try { f(); return 'ok'; } catch (e) { return e.name; } };
                return JSON.stringify([name(() => r.test('a')), name(() => r.exec('a')), r.lastIndex]);
            })()
            """).Should().Be(expected);
    }

    /// <summary>
    /// Scripts that exercise the lanes around the property rather than around one failure: a lastIndex that is not
    /// a number is coerced once, by the lane that reads it, and a number is written back only where the specification
    /// writes; a coercion that redefines the property is seen by the write that follows it; the property descriptor
    /// and <c>Reflect.ownKeys</c> after the lanes have written it; a subclass of <c>RegExp</c>; and a receiver that is
    /// not a regexp at all. Each row is a name, a script returning a string, and the string V8 returns.
    /// </summary>
    [TestCaseSource(nameof(ScenarioRows))]
    public void ALaneObservesLastIndexExactlyAsV8Does(string name, string script, string expected)
    {
        using var engine = new Engine();

        engine.Evaluate(script).Should().Be(expected, name);
    }

    public static TestCases<string, string, string> ScenarioRows() => new()
    {
        { "coerceTestG", """(() => { const log = []; const r = /a/g; r.lastIndex = { valueOf() { log.push('valueOf'); return 1; } }; const t = r.test('aaa'); log.push(t, r.lastIndex); return JSON.stringify(log); })()""", """["valueOf",true,2]""" },
        { "coerceTestNonG", """(() => { const log = []; const r = /a/; r.lastIndex = { valueOf() { log.push('valueOf'); return 1; } }; const t = r.test('aaa'); log.push(t, typeof r.lastIndex); return JSON.stringify(log); })()""", """["valueOf",true,"object"]""" },
        { "coerceExecG", """(() => { const log = []; const r = /a/g; r.lastIndex = { valueOf() { log.push('valueOf'); return 2; } }; const m = r.exec('aaa'); log.push(m.index, r.lastIndex); return JSON.stringify(log); })()""", """["valueOf",2,3]""" },
        { "coerceMatchSearch", """(() => { const log = []; const r = /a/y; r.lastIndex = { valueOf() { log.push('valueOf'); return 0; } }; const x = 'a'.search(r); log.push(x, typeof r.lastIndex, r.lastIndex && r.lastIndex.valueOf ? 'obj' : r.lastIndex); return JSON.stringify(log); })()""", """[0,"object","obj"]""" },
        { "coerceReplaceNonG", """(() => { const log = []; const r = /a/; r.lastIndex = { valueOf() { log.push('valueOf'); return 0; } }; const x = 'aa'.replace(r, 'b'); log.push(x, typeof r.lastIndex); return JSON.stringify(log); })()""", """["valueOf","ba","object"]""" },
        { "freezeDuringCoercionExec", """(() => { const r = /a/g; r.lastIndex = { valueOf() { Object.defineProperty(r, 'lastIndex', { writable: false }); return 0; } }; try { r.exec('a'); return 'no throw'; } catch (e) { return e.name; } })()""", """TypeError""" },
        { "freezeDuringCoercionTest", """(() => { const r = /a/g; r.lastIndex = { valueOf() { Object.defineProperty(r, 'lastIndex', { writable: false }); return 0; } }; try { r.test('a'); return 'no throw'; } catch (e) { return e.name; } })()""", """TypeError""" },
        { "freezeDuringCoercionNonG", """(() => { const r = /a/; r.lastIndex = { valueOf() { Object.defineProperty(r, 'lastIndex', { writable: false }); return 0; } }; try { return JSON.stringify([r.test('a'), r.exec('a').index]); } catch (e) { return e.name; } })()""", """[true,0]""" },
        { "overwriteDuringCoercion", """(() => { const r = /a/g; r.lastIndex = { valueOf() { r.lastIndex = 7; return 0; } }; const t = r.test('aaa'); return JSON.stringify([t, r.lastIndex]); })()""", """[true,1]""" },
        { "overwriteDuringCoercionExec", """(() => { const r = /a/g; r.lastIndex = { valueOf() { r.lastIndex = 7; return 1; } }; const m = r.exec('aaa'); return JSON.stringify([m.index, r.lastIndex]); })()""", """[1,2]""" },
        { "recompileDuringCoercion", """(() => { const r = /a/g; r.lastIndex = { valueOf() { r.compile('b', 'g'); return 0; } }; return JSON.stringify([r.test('b'), r.lastIndex]); })()""", """[true,1]""" },
        { "descAfterGlobalTest", """(() => { const r = /a/g; r.test('xa'); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":2,"writable":true,"enumerable":false,"configurable":false}""" },
        { "descAfterGlobalExecMiss", """(() => { const r = /a/g; r.lastIndex = 1; r.exec('b'); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":0,"writable":true,"enumerable":false,"configurable":false}""" },
        { "descAfterGlobalMatch", """(() => { const r = /a/g; r.lastIndex = 3; 'aa'.match(r); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":0,"writable":true,"enumerable":false,"configurable":false}""" },
        { "descAfterGlobalReplace", """(() => { const r = /a/g; r.lastIndex = 3; 'aa'.replace(r, 'b'); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":0,"writable":true,"enumerable":false,"configurable":false}""" },
        { "descAfterSticky", """(() => { const r = /a/y; r.test('ab'); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":1,"writable":true,"enumerable":false,"configurable":false}""" },
        { "descAfterDefine", """(() => { const r = /a/g; r.test('a'); Object.defineProperty(r, 'lastIndex', { writable: false }); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":1,"writable":false,"enumerable":false,"configurable":false}""" },
        { "descAfterDefineValue", """(() => { const r = /a/g; Object.defineProperty(r, 'lastIndex', { value: 2 }); r.test('aaa'); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":3,"writable":true,"enumerable":false,"configurable":false}""" },
        { "descAfterFreeze", """(() => { const r = /a/g; r.test('a'); Object.freeze(r); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":1,"writable":false,"enumerable":false,"configurable":false}""" },
        { "descAfterSearch", """(() => { const r = /a/g; r.lastIndex = 2; 'ba'.search(r); return JSON.stringify(Object.getOwnPropertyDescriptor(r, 'lastIndex')); })()""", """{"value":2,"writable":true,"enumerable":false,"configurable":false}""" },
        { "keysAfterLanes", """(() => { const r = /a/g; r.foo = 1; r[2] = 'x'; r.bar = 2; const s = Symbol('s'); r[s] = 1; r.test('a'); r.exec('a'); 'a'.match(r); 'a'.replace(r, 'b'); return JSON.stringify(Reflect.ownKeys(r).map(String)); })()""", """["2","lastIndex","foo","bar","Symbol(s)"]""" },
        { "keysBeforeLanes", """(() => { const r = /a/g; r.foo = 1; r[2] = 'x'; r.bar = 2; const s = Symbol('s'); r[s] = 1; return JSON.stringify(Reflect.ownKeys(r).map(String)); })()""", """["2","lastIndex","foo","bar","Symbol(s)"]""" },
        { "getOwnPropertyNames", """(() => { const r = /a/g; r.foo = 1; r.test('a'); return JSON.stringify(Object.getOwnPropertyNames(r)); })()""", """["lastIndex","foo"]""" },
        { "keysFrozen", """(() => { const r = /a/g; r.foo = 1; Object.freeze(r); return JSON.stringify(Reflect.ownKeys(r)); })()""", """["lastIndex","foo"]""" },
        { "enumerable", """(() => { const r = /a/g; r.foo = 1; r.test('a'); return JSON.stringify([Object.keys(r), r.propertyIsEnumerable('lastIndex'), 'lastIndex' in r, r.hasOwnProperty('lastIndex'), delete r.lastIndex]); })()""", """[["foo"],false,true,true,false]""" },
        { "subclassExec", """(() => { class R extends RegExp {} const r = new R('a', 'g'); const m = 'aXa'.match(r); r.lastIndex = 0; const t1 = r.test('aXa'); return JSON.stringify([m, t1, r.lastIndex, r instanceof R, Object.getPrototypeOf(r) === R.prototype]); })()""", """[["a","a"],true,1,true,true]""" },
        { "subclassFrozen", """(() => { class R extends RegExp {} const out = []; for (const lane of [r => r.exec('a'), r => r.test('a'), r => 'a'.match(r), r => 'a'.replace(r, 'b'), r => 'a'.search(r)]) { const r = new R('a', 'g'); Object.freeze(r); try { lane(r); out.push('ok'); } catch (e) { out.push(e.name); } } return JSON.stringify(out); })()""", """["TypeError","TypeError","TypeError","TypeError","TypeError"]""" },
        { "subclassNonGFrozen", """(() => { class R extends RegExp {} const r = new R('a'); Object.freeze(r); return JSON.stringify([r.test('a'), r.exec('a').index, 'a'.search(r), 'a'.replace(r, 'b'), 'a'.match(r).index]); })()""", """[true,0,0,"b",0]""" },
        { "subclassExecOverride", """(() => { let calls = 0; class R extends RegExp { exec(s) { calls++; return super.exec(s); } } const r = new R('a', 'g'); const t = r.test('aa'); const t2 = r.test('aa'); const t3 = r.test('aa'); return JSON.stringify([t, t2, t3, calls, r.lastIndex]); })()""", """[true,true,false,3,0]""" },
        { "subclassGetterLastIndexOnProto", """(() => { class R extends RegExp { get lastIndex() { return 99; } } const r = new R('a', 'g'); return JSON.stringify([r.lastIndex, r.test('aa'), r.lastIndex]); })()""", """[0,true,1]""" },
        { "ownExecProperty", """(() => { let calls = 0; const r = /a/g; r.exec = function (s) { calls++; return RegExp.prototype.exec.call(this, s); }; return JSON.stringify([r.test('aa'), r.test('aa'), r.test('aa'), calls, r.lastIndex]); })()""", """[true,true,false,3,0]""" },
        { "protoNull", """(() => { const r = /a/g; Object.setPrototypeOf(r, null); return JSON.stringify([typeof r.exec, r.lastIndex, RegExp.prototype.test.call(r, 'a'), r.lastIndex]) })()""", """["undefined",0,true,1]""" },
        { "proxyReceiver", """(() => { const r = /a/g; const p = new Proxy(r, {}); try { return JSON.stringify([RegExp.prototype.test.call(p, 'aa')]); } catch (e) { return e.name; } })()""", """TypeError""" },
        { "thisIsPlainObject", """(() => { const o = { lastIndex: 0, exec(s) { this.lastIndex = 5; return null; } }; return JSON.stringify([RegExp.prototype.test.call(o, 'a'), o.lastIndex]); })()""", """[false,5]""" },
        { "thisIsPlainObjectReplace", """(() => { let n = 0; const o = { lastIndex: 3, flags: 'g', exec(s) { return n++ ? null : Object.assign(['x'], { index: 0 }); } }; return JSON.stringify([RegExp.prototype[Symbol.replace].call(o, 'abc', 'Z'), o.lastIndex]); })()""", """["Zbc",0]""" },
        { "thisIsPlainObjectSearch", """(() => { const o = { lastIndex: 3, exec(s) { return null; } }; return JSON.stringify([RegExp.prototype[Symbol.search].call(o, 'abc'), o.lastIndex]); })()""", """[-1,3]""" },
        { "searchRestores", """(() => { const r = /a/g; r.lastIndex = 2; const x = 'bba'.search(r); return JSON.stringify([x, r.lastIndex]); })()""", """[2,2]""" },
        { "searchRestoresObj", """(() => { const o = { valueOf() { return 1; } }; const r = /a/; r.lastIndex = o; const x = 'ba'.search(r); return JSON.stringify([x, r.lastIndex === o]); })()""", """[1,true]""" },
        { "searchSticky", """(() => { const r = /a/y; r.lastIndex = 1; const x = 'ba'.search(r); return JSON.stringify([x, r.lastIndex]); })()""", """[-1,1]""" },
        { "splitFrozen", """(() => { const r = /,/g; Object.freeze(r); return JSON.stringify('a,b,c'.split(r)); })()""", """["a","b","c"]""" },
        { "matchAllFrozen", """(() => { const r = /a/g; Object.freeze(r); return JSON.stringify([...'aXa'.matchAll(r)].map(m => m.index)); })()""", """[0,2]""" },
        { "matchAllLastIndex", """(() => { const r = /a/g; r.lastIndex = 1; return JSON.stringify([...'aXa'.matchAll(r)].map(m => m.index)); })()""", """[2]""" },
        { "matchResets", """(() => { const r = /a/g; r.lastIndex = 2; const m = 'aaa'.match(r); return JSON.stringify([m, r.lastIndex]); })()""", """[["a","a","a"],0]""" },
        { "replaceFnReads", """(() => { const r = /a/g; const seen = []; 'aaa'.replace(r, (m, i) => { seen.push(r.lastIndex); return 'b'; }); return JSON.stringify([seen, r.lastIndex]); })()""", """[[0,0,0],0]""" },
        { "replaceNonGKeepsMinusZero", """(() => { const r = /a/; r.lastIndex = -0; 'a'.replace(r, 'b'); return JSON.stringify([Object.is(r.lastIndex, -0)]); })()""", """[true]""" },
        { "execLoop", """(() => { const r = /a/g; const out = []; let m; while ((m = r.exec('aXaXa'))) { out.push([m.index, r.lastIndex]); } out.push(r.lastIndex); return JSON.stringify(out); })()""", """[[0,1],[2,3],[4,5],0]""" },
        { "testLoop", """(() => { const r = /a/g; const out = []; while (r.test('aXaXa')) { out.push(r.lastIndex); } out.push(r.lastIndex); return JSON.stringify(out); })()""", """[1,3,5,0]""" },
        { "stickyLoop", """(() => { const r = /a/y; const out = []; while (r.test('aaXa')) { out.push(r.lastIndex); } out.push(r.lastIndex); return JSON.stringify(out); })()""", """[1,2,0]""" },
        { "emptyMatchAdvance", """(() => { const r = /(?:)/g; return JSON.stringify(['abc'.match(r), 'abc'.replace(r, '-'), r.lastIndex]); })()""", """[["","","",""],"-a-b-c-",0]""" },
        { "unicodeEmpty", """(() => { const r = /(?:)/gu; return JSON.stringify(['a😀'.replace(r, '-'), r.lastIndex]); })()""", """["-a-😀-",0]""" },
        { "lastIndexGreaterThanLength", """(() => { const r = /a/g; r.lastIndex = 9; const t = r.test('a'); return JSON.stringify([t, r.lastIndex]); })()""", """[false,0]""" },
        { "stickyPastLength", """(() => { const r = /a/y; r.lastIndex = 9; const t = r.test('a'); return JSON.stringify([t, r.lastIndex]); })()""", """[false,0]""" },
        { "lastIndexLargeDouble", """(() => { const r = /a/g; r.lastIndex = 2 ** 40; const t = r.test('a'); return JSON.stringify([t, r.lastIndex]); })()""", """[false,0]""" },
        { "lastIndexNonWritableValue", """(() => { const r = /a/g; Object.defineProperty(r, 'lastIndex', { value: 1, writable: false }); const a = (() => { try { return r.test('aa'); } catch (e) { return e.name; } })(); return JSON.stringify([a, r.lastIndex]); })()""", """["TypeError",1]""" },
        { "lastIndexNonWritableNonGlobalValueKept", """(() => { const r = /a/; Object.defineProperty(r, 'lastIndex', { value: 4, writable: false }); return JSON.stringify([r.test('aaaaa'), r.exec('aaaaa').index, r.lastIndex]); })()""", """[true,0,4]""" },
        { "redefineWritableBack", """(() => { const r = /a/g; Object.defineProperty(r, 'lastIndex', { writable: false }); try { Object.defineProperty(r, 'lastIndex', { writable: true }); return 'no throw'; } catch (e) { return e.name; } })()""", """TypeError""" },
        { "defineAccessorRejected", """(() => { const r = /a/g; try { Object.defineProperty(r, 'lastIndex', { get() { return 1; } }); return 'no throw'; } catch (e) { return e.name; } })()""", """TypeError""" },
        { "deleteRejected", """(() => { 'use strict'; const r = /a/g; try { delete r.lastIndex; return 'no throw'; } catch (e) { return e.name; } })()""", """TypeError""" },
        { "strictAssignNonWritable", """(() => { 'use strict'; const r = /a/g; Object.defineProperty(r, 'lastIndex', { writable: false }); try { r.lastIndex = 1; return 'no throw'; } catch (e) { return e.name; } })()""", """TypeError""" },
    };

    /// <summary>
    /// <c>lastIndex</c> holding a string, a negative number, <c>NaN</c>, a fraction, an infinity, <c>-0</c>, a
    /// string that is not a number, <c>null</c>, <c>undefined</c> or a boolean: what <c>test</c> and <c>exec</c>
    /// report, what the property holds afterwards, and its type. The array is
    /// <c>[test result, lastIndex after test, its type, exec index, lastIndex after exec, its type]</c>.
    /// </summary>
    [TestCaseSource(nameof(ValueRows))]
    public void ALastIndexOfAnyValueIsReadAndWrittenAsTheSpecificationSays(string value, string flags, string expected)
    {
        using var engine = new Engine();

        engine.Evaluate($$"""
            (() => {
                const r = new RegExp('a', '{{flags}}'); r.lastIndex = {{value}};
                const t = r.test('aaa');
                const r2 = new RegExp('a', '{{flags}}'); r2.lastIndex = {{value}};
                const m = r2.exec('aaa');
                return JSON.stringify([t, Object.is(r.lastIndex, -0) ? '-0' : String(r.lastIndex), typeof r.lastIndex,
                    m === null ? null : m.index, String(r2.lastIndex), typeof r2.lastIndex]);
            })()
            """).Should().Be(expected);
    }

    public static TestCases<string, string, string> ValueRows() => new()
    {
        { "'2'", "g", """[true,"3","number",2,"3","number"]""" },
        { "'2'", "y", """[true,"3","number",2,"3","number"]""" },
        { "'2'", "", """[true,"2","string",0,"2","string"]""" },
        { "-5", "g", """[true,"1","number",0,"1","number"]""" },
        { "-5", "y", """[true,"1","number",0,"1","number"]""" },
        { "-5", "", """[true,"-5","number",0,"-5","number"]""" },
        { "NaN", "g", """[true,"1","number",0,"1","number"]""" },
        { "NaN", "y", """[true,"1","number",0,"1","number"]""" },
        { "NaN", "", """[true,"NaN","number",0,"NaN","number"]""" },
        { "1.7", "g", """[true,"2","number",1,"2","number"]""" },
        { "1.7", "y", """[true,"2","number",1,"2","number"]""" },
        { "1.7", "", """[true,"1.7","number",0,"1.7","number"]""" },
        { "Infinity", "g", """[false,"0","number",null,"0","number"]""" },
        { "Infinity", "y", """[false,"0","number",null,"0","number"]""" },
        { "Infinity", "", """[true,"Infinity","number",0,"Infinity","number"]""" },
        { "-0", "g", """[true,"1","number",0,"1","number"]""" },
        { "-0", "y", """[true,"1","number",0,"1","number"]""" },
        { "-0", "", """[true,"-0","number",0,"0","number"]""" },
        { "'abc'", "g", """[true,"1","number",0,"1","number"]""" },
        { "'abc'", "y", """[true,"1","number",0,"1","number"]""" },
        { "'abc'", "", """[true,"abc","string",0,"abc","string"]""" },
        { "null", "g", """[true,"1","number",0,"1","number"]""" },
        { "null", "y", """[true,"1","number",0,"1","number"]""" },
        { "null", "", """[true,"null","object",0,"null","object"]""" },
        { "undefined", "g", """[true,"1","number",0,"1","number"]""" },
        { "undefined", "y", """[true,"1","number",0,"1","number"]""" },
        { "undefined", "", """[true,"undefined","undefined",0,"undefined","undefined"]""" },
        { "true", "g", """[true,"2","number",1,"2","number"]""" },
        { "true", "y", """[true,"2","number",1,"2","number"]""" },
        { "true", "", """[true,"true","boolean",0,"true","boolean"]""" },
    };

    /// <summary>
    /// A regexp a host built from a .NET <see cref="Regex"/> keeps .NET semantics, and its <c>test</c> and
    /// <c>exec</c> lanes are the ones that read the matcher directly; they read and write lastIndex the same way.
    /// </summary>
    [TestCase("g", "r.lastIndex = 1; JSON.stringify([r.test('aaa'), r.lastIndex])", "[true,2]")]
    [TestCase("g", "JSON.stringify([0, 1, 2, 3].flatMap(() => { const m = r.exec('aaa'); return [m ? m.index : null, r.lastIndex]; }))", "[0,1,1,2,2,3,null,0]")]
    [TestCase("g", "r.lastIndex = 2; JSON.stringify(['aXa'.match(r), r.lastIndex, 'aXa'.replace(r, 'b'), r.lastIndex])", """[["a","a"],0,"bXb",0]""")]
    [TestCase("g", "r.lastIndex = 9; JSON.stringify([r.test('a'), r.lastIndex])", "[false,0]")]
    public void AHostRegexReadsAndWritesLastIndexLikeAScriptOne(string flags, string script, string expected)
    {
        using var engine = new Engine();
        engine.SetValue("r", engine.Realm.Intrinsics.RegExp.Construct(new Regex("a"), flags: flags));

        engine.Evaluate(script).Should().Be(expected);
    }

    [TestCase("g", Writable, """["TypeError","TypeError","TypeError","TypeError","TypeError"]""")]
    [TestCase("g", Frozen, """["TypeError","TypeError","TypeError","TypeError","TypeError"]""")]
    [TestCase("", Writable, """[true,0,0,"x",0]""")]
    [TestCase("", Frozen, """[true,0,0,"x",0]""")]
    public void AHostRegexWithANonWritableLastIndexRaisesWhereItWrites(string flags, string freeze, string expected)
    {
        using var engine = new Engine();
        engine.SetValue("host", engine.Realm.Intrinsics.RegExp.Construct(new Regex("a"), flags: flags));

        // Each lane gets its own regexp's worth of state by running against the same non-writable property: a
        // write that is specified raises every time, and none is specified for the regexp without flags.
        engine.Evaluate($$"""
            (() => {
                const r = host;
                {{freeze}}
                const name = f => { try { return f(); } catch (e) { return e.name; } };
                return JSON.stringify([
                    name(() => r.test('a')), name(() => r.exec('a')), name(() => 'a'.match(r)),
                    name(() => 'a'.replace(r, 'x')), name(() => 'a'.search(r))
                ].map(v => v !== null && typeof v === 'object' ? v.index : v));
            })()
            """).Should().Be(expected);
    }
}
