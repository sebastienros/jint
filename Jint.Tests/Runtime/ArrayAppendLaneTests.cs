namespace Jint.Tests.Runtime;

/// <summary>
/// Pins the dense-append fast path (ArrayInstance.TryAppendDense): computed-index writes at exactly
/// the current length append in place, and every restricted state defers to the full spec path.
/// </summary>
public class ArrayAppendLaneTests
{
    [Fact]
    public void AppendsBuildDenseArraysWithCorrectLength()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            (function () {
                var m = [];
                for (var i = 0; i < 10; i++) { m[i] = i * 2; }
                var lazy = new Array(3);
                lazy[3] = 'x';
                var viaLength = [];
                viaLength[viaLength.length] = 'a';
                viaLength[viaLength.length] = 'b';
                return m.join(',') + '|' + m.length + '|' + lazy.length + '|' + lazy[0] + '|' + viaLength.join('');
            })()
            """).AsString();

        result.Should().Be("0,2,4,6,8,10,12,14,16,18|10|4|undefined|ab");
    }

    [Fact]
    public void NonExtensibleAndNonWritableLengthStillThrowInStrictMode()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            (function () {
                'use strict';
                var r = [];
                var sealedArr = [1];
                Object.preventExtensions(sealedArr);
                try { sealedArr[1] = 2; r.push('no-throw'); } catch (e) { r.push(e instanceof TypeError); }
                var fixedLen = [1];
                Object.defineProperty(fixedLen, 'length', { writable: false });
                try { fixedLen[1] = 2; r.push('no-throw'); } catch (e) { r.push(e instanceof TypeError); }
                var frozen = Object.freeze([]);
                try { frozen[0] = 1; r.push('no-throw'); } catch (e) { r.push(e instanceof TypeError); }
                return r.join(',') + '|' + sealedArr.length + '|' + fixedLen.length + '|' + frozen.length;
            })()
            """).AsString();

        result.Should().Be("true,true,true|1|1|0");
    }

    [Fact]
    public void HoleFillAndOutOfOrderWritesKeepSpecBehavior()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            (function () {
                var a = [];
                a[2] = 'c';        // out-of-order: not an append (length 0 -> 3 with holes)
                a[0] = 'a';        // hole fill below length
                var holes = (1 in a) ? 'no-hole' : 'hole';
                return a.length + '|' + a[0] + '|' + a[2] + '|' + holes;
            })()
            """).AsString();

        result.Should().Be("3|a|c|hole");
    }

    [Fact]
    public void AppendAfterCapacityGrowthKeepsElements()
    {
        var engine = new Engine();
        var result = engine.Evaluate("""
            (function () {
                var a = [];
                for (var i = 0; i < 100; i++) { a[i] = i; }
                var ok = true;
                for (var j = 0; j < 100; j++) { if (a[j] !== j) { ok = false; } }
                return ok + '|' + a.length;
            })()
            """).AsString();

        result.Should().Be("true|100");
    }

    // A computed write may resolve its base and key once and store into the dense backing without a Reference.
    // What that must not change: the key is taken before the right-hand side runs, and the store meets whatever
    // the right-hand side left behind.
    // https://tc39.es/ecma262/#sec-assignment-operators-runtime-semantics-evaluation
    // https://tc39.es/ecma262/#sec-putvalue
    [Theory]
    [InlineData("const a = [0, 0]; let i = 0; a[i] = (i = 1, 5); return a.join();", "5,0")]
    [InlineData("const a = [1, 2, 3]; let i = 2; a[i] = (a.length = 0, 9); return a.length + ',' + (0 in a);", "3,false")]
    [InlineData("const a = [7]; let i = -0; a[i] = 1; return Object.keys(a).join() + a[0];", "01")]
    [InlineData("const a = [7]; let i = 4294967295; a[i] = 1; return a.length + ',' + a[4294967295];", "1,1")]
    [InlineData("'use strict'; const a = Object.freeze([1]); let i = 0; try { a[i] = 2; return 'no-throw'; } catch (e) { return (e instanceof TypeError) + ',' + a[0]; }", "true,1")]
    [InlineData("let got; Object.defineProperty(Array.prototype, 1, { set(v) { got = v; }, configurable: true }); const a = [0]; let i = 1; a[i] = 9; return got + ',' + a.length;", "9,1")]
    [InlineData("const a = [0]; const log = []; a[{ toString() { log.push('k'); return 0; } }] = (log.push('r'), 2); return log.join() + '|' + a[0];", "r,k|2")]
    [InlineData("const log = []; const a = []; const k = () => { log.push('k'); return 0; }; const v = () => { log.push('v'); return 1; }; a[k()] = v(); return log.join();", "k,v")]
    [InlineData("const o = { x: 1 }; o['x'] = 2; return '' + o.x;", "2")]
    [InlineData("const a = [1]; a[0] = 2; a[1] = 3; a[1.5] = 4; const o = {}; o[0] = 5; o[1.5] = 6; return a.join() + '|' + a.length + ',' + a[1.5] + '|' + Object.keys(o).join();", "2,3|2,4|0,1.5")]
    [InlineData("const a = [0]; let i = 0; a[i + 1] = 1; const s = { k: 2 }; a[s.k] = 2; const o = {}; let k = 'p'; o[k] = 3; const q = Symbol(); o[q] = 4; return a.join() + '|' + o.p + o[q];", "0,1,2|34")]
    [InlineData("const a = []; let i = -1; a[i] = 1; i = 1.5; a[i] = 2; i = NaN; a[i] = 3; i = Infinity; a[i] = 4; return a.length + '|' + Object.keys(a).join();", "0|-1,1.5,NaN,Infinity")]
    [InlineData("const log = []; const a = []; Object.setPrototypeOf(a, new Proxy(Array.prototype, { set(t, k, v) { log.push(k + '=' + v); return true; } })); let i = 0; a[i] = 1; a[0] = 2; return log.join() + '|' + a.length;", "0=1,0=2|0")]
    [InlineData("let log = ''; Object.setPrototypeOf(Array.prototype, new Proxy(Object.prototype, { set(t, k, v, r) { log += k + '=' + v + ';'; return Reflect.set(t, k, v, r); } })); const a = []; let i = 0; a[i] = 1; a[1] = 2; return log + '|' + a.length + ',' + a[0] + a[1];", "0=1;1=2;|2,12")]
    [InlineData("const t = new Uint8Array(2); let i = 0; t[i] = 257; i = 5; t[i] = 1; t[1] = { valueOf() { return 7; } }; return t.join() + '|' + t.length + ',' + (5 in t);", "1,7|2,false")]
    [InlineData("const a = [0]; const x = 2, y = 3, z = 4, w = 5; let i = 0; a[i] = x * y + z * w; a[1] = x * y - z * w; i = 2; a[i] = a[0] * a[0] + a[1] * a[1]; return a.join();", "26,-14,872")]
    [InlineData("const a = []; let n = 0; const o = { valueOf() { n++; return 2; } }; let i = 0; a[i] = o * o + o * o; return a[0] + ',' + n;", "8,4")]
    [InlineData("let i = 0; arguments[i] = 2; return '' + p;", "2")]
    [InlineData("const t = new Float64Array(2); const x = 2, y = 3; let i = 0; t[i] = x * y + x * x; t[1] = x * y - x * x; return t.join();", "10,2")]
    [InlineData("const a = [0]; const o = { __proto__: a, m() { super[0] = 5; } }; o.m(); return a[0] + ',' + o[0];", "0,5")]
    public void ComputedWriteKeepsSpecBehavior(string body, string expected)
    {
        // p is the mapped argument the `arguments` row writes through.
        var result = new Engine().Evaluate($"(function (p) {{ {body} }})(1)").AsString();

        result.Should().Be(expected);
    }

    // PutValue converts a nullish base after the right-hand side has run, and before the key is converted.
    [Theory]
    [InlineData("null")]
    [InlineData("undefined")]
    public void ComputedWriteToNullishBaseThrowsAfterTheRightHandSide(string nullish)
    {
        var result = new Engine().Evaluate($$"""
            (function (base) {
                const log = [];
                const key = { toString() { log.push('toString'); return 'x'; } };
                const fail = () => { throw new RangeError(); };
                let i = 0;
                try { base[i] = (log.push('r1'), 1); } catch (e) { log.push(e.constructor.name); }
                try { base[0] = (log.push('r2'), 1); } catch (e) { log.push(e.constructor.name); }
                try { base[key] = (log.push('r3'), 1); } catch (e) { log.push(e.constructor.name); }
                try { base[(log.push('k'), 'x')] = (log.push('r4'), 1); } catch (e) { log.push(e.constructor.name); }
                try { base[i] = fail(); } catch (e) { log.push(e.constructor.name); }
                return log.join();
            })({{nullish}})
            """).AsString();

        result.Should().Be("r1,TypeError,r2,TypeError,r3,TypeError,k,r4,TypeError,RangeError");
    }

    [Fact]
    public void ComputedWriteSuspendedInItsRightHandSideKeepsItsKey()
    {
        var engine = new Engine();

        engine.Evaluate("""
            (function () {
                function* g() { const a = [0, 0]; let i = 0; a[i] = (i = 1, yield); a[i] = yield; return a.join(); }
                const it = g();
                it.next();
                it.next(5);
                return it.next(6).value;
            })()
            """).AsString().Should().Be("5,6");

        engine.Evaluate("""
            (async function () { const a = [0, 0]; let i = 0; a[i] = (i = 1, await 5); a[i] = await 6; return a.join(); })()
            """).UnwrapIfPromise().AsString().Should().Be("5,6");
    }
}
