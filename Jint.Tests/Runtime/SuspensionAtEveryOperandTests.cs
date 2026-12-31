#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// An <c>await</c> or a <c>yield</c> in place of an operand changes nothing that a script can see except when
/// the operand arrives.
/// </summary>
/// <remarks>
/// <para>
/// A suspended body resumes by running its statement again, so every handler with several operands has to keep
/// what it has finished. This test asks each of them the same question. In a case, <c>«…»</c> marks an operand
/// that may suspend. The case first runs as an ordinary method. Then it runs again for each operand, and once
/// for all of them, with the operand behind an <c>await</c>, a <c>yield</c> or a <c>yield*</c>, in an async
/// function, a generator and an async generator. The log of every evaluation, conversion, property access and
/// call has to be the same, and so does the result.
/// </para>
/// <para>
/// Each run also ends the operand with a rejection or <c>throw()</c>, which has to look like an operand that
/// throws, and with <c>return()</c>, which has to clean up like one. Two activations of the same function run in
/// turns, and each goes through the case twice, so state that is kept in the wrong place shows. In one more run an
/// operand fails in the first round only and the error is caught. The numbers and objects of that round are
/// marked, so state that the failure left behind shows in the second round.
/// </para>
/// <para>
/// To cover a new handler, add a case. <c>Harness</c> says what the helpers of a case do. Not covered here are
/// <c>super(…)</c>, which only an async arrow function in a constructor can suspend, and decorators, which 4.x
/// evaluates again from the first one when one of them suspends (sebastienros/jint#4402 is on main only).
/// </para>
/// </remarks>
public class SuspensionAtEveryOperandTests
{
    [Theory]
    // Operators
    [InlineData("r = «t(1)» + «t(2)»;")]
    [InlineData("r = «t(1)» + «t(2)» * «t(3)» - «t(4)»;")]
    [InlineData("r = «t('x')» + «num('b', 1)» + «t('y')»;")]
    [InlineData("r = «num('a', 5)» < «num('b', 7)»;")]
    [InlineData("r = «num('a', 5)» >= «num('b', 7)»;")]
    [InlineData("r = «num('a', 2)» ** «num('b', 3)»;")]
    [InlineData("r = «num('a', 6)» & «num('b', 3)» | «t(8)» << «t(1)»;")]
    [InlineData("r = «num('a', 1)» == «t(1)»;")]
    [InlineData("r = «t(1)» !== «t(2)»;")]
    [InlineData("r = «key('k', 'p')» in «o('b', { p: 1 })»;")]
    [InlineData("r = «t([], 'a')» instanceof «o('C', Array)»;")]
    [InlineData("r = #x in «t(this, 'this')»;")]
    [InlineData("r = «t(0)» || «t(2)»;")]
    [InlineData("r = «t(0)» && «t(2)» || «t(3)»;")]
    [InlineData("r = «t(null)» ?? «t(2)»;")]
    [InlineData("r = «t(true)» ? «t(1)» : «t(2)»;")]
    [InlineData("r = «t(1)» + («t(0)» ? «t(2)» : «t(3)»);")]
    [InlineData("r = [-«num('a', 1)», +«num('b', 2)», ~«num('c', 3)», !«t(0)», typeof «t('s')», void «t(4)»];")]
    [InlineData("r = [delete «o('a', { p: 1 })».p, delete «o('b', { q: 1 })»[«key('k', 'q')»]];")]
    [InlineData("r = («t(1)», «t(2)», «t(3)»);")]
    [InlineData("r = typeof «t('s')» === 'string' && «t(3)» % 2 === 1 && «t('a')» < 'b';")]

    // Lanes over names and constants, beside operands that suspend and change those names
    [InlineData("let x = 1, n = 3; r = [x < n, x < 2, «t((x = 5, 1))», x < n, x >= 5, «t((n = 9, 2))», x <= n, n !== 9];")]
    [InlineData("let x = 1, a = [7, 8]; r = [x < a.length, «t((x = 2, 1))», x < a.length, «t((a = 'xyz', 2))», x < a.length];")]
    [InlineData("let x = 7; r = [x % 3 === 1, x % 3, «t((x = 8, 1))», x % 3 === 1, x % 3 != 1, «t((x = 10, 2))», x % 3 == 1];")]
    [InlineData("let x = 6, y = 3; r = [x & y, x | 8, «t((x = 5, 1))», x ^ y, x << 1, «t((y = 1, 2))», x >>> y];")]
    [InlineData("let x = 6, y = 4; r = [x - y, x * y, «t((x = 9, 1))», x / 2, 2 - x, «t((y = 7, 2))», x % y, x + y];")]
    [InlineData("let x = 6, y = 4; r = x * y + «t((x = 1, 1))» - (x - y) * «t((y = 2, 3))» + (x | y);")]
    [InlineData("let x = 1; r = x + 1 + «t((x = 5, 1))» + (x + 1) + «t((x = 7, 2))» + x;")]
    [InlineData("let x = 1; r = «fn('f', 1)»(x < 10, x + 1, «t((x = 20, 1))», x < 10, x + 1, «t((x = 5, 2))», x % 2 === 1, x & 4);")]
    [InlineData("let x = 1; r = `${x + 1}${«t((x = 5, 1))»}${x < 2}${«t((x = 8, 2))»}${x & 12}`;")]
    [InlineData("let x = 1, a = x + 1, b = «t((x = 5, 2))», c = x * b, d = x < «t((a = 9, 3))», e = x < a; r = [a, b, c, d, e];")]
    [InlineData("let x = 1, y = 2; if (x < y && «t((x = 3, true))» && x > y) r = x % 2 === 1 ? «t((x = 4, 1))» + x * y : 'no'; else r = 'else';")]
    [InlineData("let x = 1, y = 2; if (x > y) r = 'no'; else if (x % 2 === 1) { «t((x = 2, 1))»; if (x % 2 === 0) r = x ^ y; }")]
    [InlineData("let x = 0, n = 4; while (x < n) { if (x % 2 === 1) «t((n = 3, 1))»; x = x + 1; r = (r ?? 0) + x * «t(n)»; }")]
    [InlineData("let x, n = 3; for (x = 0; x < n; x = x + 1) { r = (r ?? 0) + x * n; «t((n = 2, 1))»; r += x - n; }")]
    [InlineData("let x = 0, n = 5; do { «t((n = n - 1, x))»; x = x + 1; r = x ^ n; } while (x < n);")]
    [InlineData("let x = 2, y = 3, s = 1; s += x * y + «t((x = 4, 1))»; s -= x - y; s *= «t((y = 2, 5))»; s += x * y; r = s;")]
    [InlineData("let x = 2, y = 3; const m = [[1, 2], [3, 4]], q = {}; q[«t((x = 5, 'p'))»] = m[0][1] * x + m[1][0] * y - x * y; r = [q.p, «t((y = 7, 1))», q.p = x * y + y * 2, q];")]
    [InlineData("let x = 2, y = 1; const m = [[1, 2], [3, 4]]; r = [m[x - 1][y] = m[0][y] * x + x * 3, «t((x = 1, m[0][1] = 9))», m[0][0] = m[0][y] * x + m[x][0] * 3, m];")]

    // Assignment and update
    [InlineData("r = [«o('a', { p: 1 })».p++, --«o('b', { q: 5 })»[«key('k', 'q')»]];")]
    [InlineData("const q = {}; «o('a', q)».p = «t(1)»; «o('b', q)»[«key('k', 'z')»] = «t(2)»; r = q;")]
    [InlineData("let x = 1, y; y = x = «t(2)»; r = [x, y];")]
    [InlineData("let x = 1; x += «t(2)»; x = x * «t(5)»; x -= «t(1)» * «t(2)»; r = x;")]
    [InlineData("let s = 'a'; s += «t('b')»; s += «t('c')» + «t('d')»; s = s + «t('e')»; r = s;")]
    [InlineData("const q = { p: 1 }; «o('a', q)».p += «t(2)»; «o('b', q)»[«key('k', 'p')»] **= «num('n', 2)»; r = q;")]
    [InlineData("const q = { p: 0, n: null }; «o('a', q)».p ||= «t(2)»; «o('b', q)»[«key('k', 'n')»] ??= «t(3)»; «o('c', q)».p &&= «t(4)»; r = q;")]
    [InlineData("const q = { p: 1 }; «o('a', q)».p ||= «t(2)»; «o('b', q)»[«key('k', 'p')»] ??= «t(3)»; r = q;")]
    [InlineData("let f = 0; f ||= «t(1)»; f &&= «t(2)»; f ??= «t(3)»; r = f;")]
    [InlineData("const a = [1, 2, 3]; a[«t(0)»] = «t(5)»; a[«t(1)»]++; a[«t(2)»] += «t(1)»; a[a.length] = «t(9)»; r = a;")]
    [InlineData("«t(this, 'this')».#x = «t(5)»; r = this.#x + «t(1)»; «t(this, 'this')».#x += «t(2)»; r += this.#x;")]
    [InlineData("super.p = «t(1)»; super[«key('k', 'p')»] = «t(2)»; r = super[«key('l', 'p')»] + «t(3)»; super.p += «t(4)»;")]

    // Members and calls
    [InlineData("r = [«o('a', { p: 1 })».p, «o('b', { q: 2 })»[«key('k', 'q')»], «t([7, 8], 'c')»[«t(1)»]];")]
    [InlineData("r = [«t(null)»?.p, «o('a', { p: 1 })»?.[«key('k', 'p')»], «t(null)»?.[«t('p')»].q(«t(1)»)];")]
    [InlineData("r = «fn('f', 1)»(«t(1)», «t(2)»);")]
    [InlineData("r = «fn('f', 1)»(«t(1)», ...«list('s', [2, 3])», «t(4)», ...«t([5], 'u')»);")]
    [InlineData("r = «o('a', { m(x) { return x; } })».m(«t(1)») + «o('b', { m(x) { return x; } })»[«key('k', 'm')»](«t(2)»);")]
    [InlineData("r = [«o('a', { m: undefined })».m?.(«t(1)»), «o('b', { m() { return 2; } })»?.m?.(«t(2)»)];")]
    [InlineData("const a = o('a', { m(x) { return a; } }); a.m(«t(1)»).m(«t(2)»).m(«t(3)», «t(4)»);")]
    [InlineData("r = new («fn('K')»)(«t(1)», ...«list('s', [2])», «t(3)») instanceof Object;")]
    [InlineData("r = [this.#m(«t(1)», «t(2)»), «t(this, 'this')».#m(«t(3)»), «t(this, 'this')»?.#m(...«list('s', [4])»)];")]
    [InlineData("r = super.m(«t(1)», «t(2)») + super[«key('k', 'm')»](«t(3)»);")]
    [InlineData("r = eval(«t('1 + 1')») + «t(1)»;")]
    [InlineData("r = Math.max(«t(1)», «t(3)», Math.min(«t(2)», «t(9)»));")]
    [InlineData("r = [«t(1)», 2].map(x => x + 1).concat(«t([3])»).join(«t('-')»);")]
    [InlineData("r = typeof import(«key('k', 'nothing')», «o('w', {})»).then(null, () => 0);")]
    [InlineData("r = await «t(1)» + await «t(2)»;")]

    // Literals and templates
    [InlineData("r = [«t(1)», , «t(2)», ...«list('s', [3, 4])», «t(5)»];")]
    [InlineData("r = { a: «t(1)», [«key('k', 'b')»]: «t(2)», ...«o('s', { c: 3 })», a2: «t(4)» };")]
    [InlineData("r = Object.getOwnPropertyNames({ [«key('a', 'x')»]() {}, get [«key('b', 'y')»]() { return 1; }, set [«key('c', 'z')»](v) {}, w: «t(1)» });")]
    [InlineData("r = Object.getOwnPropertyNames({ *[«key('a', 'x')»]() {}, async [«key('b', 'y')»]() {}, async *[«key('c', 'z')»]() {} });")]
    [InlineData("r = { a: { b: «t(1)», c: [«t(2)», { d: «t(3)» }] }, e: «t(4)» };")]
    [InlineData("r = `${«key('a', 'x')»}-${«t(1)»}-${«num('b', 2)»}`;")]
    [InlineData("r = «fn('tag', 1)»`x${«t(1)»}y${«t(2)»}`;")]
    [InlineData("r = «o('a', { tag() { return 1; } })».tag`x${«t(1)»}y${«t(2)»}`;")]

    // Classes
    [InlineData("const C = class extends «t(Object, 'B')» { [«key('a', 'x')»]() {} static [«key('b', 'y')»] = 1; get [«key('c', 'z')»]() { return 1; } }; r = names(C);")]
    [InlineData("class D { static [«key('a', 'x')»]() {} [«key('b', 'y')»] = 1; static { say('block'); } } r = names(D);")]
    [InlineData("class F { *[«key('a', 'x')»]() {} static async [«key('b', 'y')»]() {} async *[«key('c', 'z')»]() {} } r = names(F);")]

    // Destructuring
    [InlineData("const { [«key('k', 'a')»]: a = «t(1)», b: { c = «t(2)» } = «o('d', {})», ...rest } = «o('s', { z: 3 })»; r = [a, c, rest];")]
    [InlineData("let [a = «t(1)», , b = «t(2)», ...[c = «t(3)»]] = «list('s', [undefined, 5])»; r = [a, b, c];")]
    [InlineData("const [{ a = «t(1)» }, [b = «t(2)»] = «list('d', [])»] = «t([{}], 's')»; r = [a, b];")]
    [InlineData("const q = {}; ({ [«key('k', 'a')»]: «o('u', q)»[«key('m', 'x')»] = «t(1)», ...«o('v', q)».rest } = «o('s', { z: 3 })»); r = q;")]
    [InlineData("const q = {}; [«o('u', q)».a = «t(1)», «o('v', q)»[«key('m', 'b')»], ...«o('w', q)».c] = «list('s', [undefined, 2, 3, 4])»; r = q;")]
    [InlineData("let a, b; r = ([a = «t(1)», { b = «t(2)» }] = «t([undefined, {}], 's')»); r = [a, b];")]
    [InlineData("const q = { a: 1, b: 2 }; [q[«t('a')»], q[«t('b')»]] = [q.b, «t(q.a)»]; r = q;")]

    // Declarations and jumps
    [InlineData("let a = «t(1)», b = a + «t(2)», c; var d = «t(3)», e = d + «t(4)»; r = [a, b, c, d, e];")]
    [InlineData("«t(1)»; { const a = «t(2)»; function f() { return a; } r = f() + «t(3)»; }")]
    [InlineData("{ class A {} const a = A, f = () => A; «t(1)»; r = a === f() && a === A; }")]
    [InlineData("return «t(1)» + «t(2)»;")]
    [InlineData("throw «t('e')» + «t('f')»;")]
    [InlineData("if («t(0)») r = «t(1)»; else if («t(2)») r = «t(3)»; else r = «t(4)»;")]
    [InlineData("switch («t(2)») { case «t(1)»: r = 'one'; break; case «t(2)»: r = «t('two')»; case «t(3)»: r += «t('x')»; break; default: r = 'none'; }")]
    [InlineData("switch («t(9)») { case «t(1)»: r = 'one'; default: r = «t('d')»; case «t(3)»: r += «t('x')»; }")]
    [InlineData("switch (1) { case 1: let x = «t(1)»; case 2: x += «t(2)»; const y = () => x; r = y() + «t(3)»; }")]
    [InlineData("switch («t(2)») { case «t(1)»: r = 'one'; break; case «t(2)»: let x = «t('two')»; r = (() => [x, round])(); }")]
    [InlineData("a: { b: { «t(1)»; if («t(1)») break a; r = 1; } r = 2; } r = [r, «t(3)»];")]

    // Names, looked up once and before the value
    [InlineData("with («o('a', { p: 1 })») { r = p + «t(2)»; p = «t(3)»; }")]
    [InlineData("with («o('a', { p: 1 })») { var p = «t(2)», v = p + «t(3)»; } r = v;")]
    [InlineData("let z = 0; const q = {}; with (q) { z = «t((q.z = 5, 1))»; } r = [z, q];")]
    [InlineData("let z = 0; const q = { z: 2 }; with (q) { z = «t((delete q.z, 1))»; } r = [z, q];")]
    [InlineData("const q = {}; with (q) { var z = «t((q.z = 5, 1))»; } r = [z, q];")]
    [InlineData("const q = {}; with (q) { for (var z = «t((q.z = 5, 1))» in {}); } r = [z, q];")]
    [InlineData("with («o('a', { p: 1, s: 2 })») { [p = «t(2)», ...s] = «list('s', [undefined, 3])»; r = [p, s]; }")]
    [InlineData("with («o('a', { p: 1, s: 2 })») { var { p = «t(2)», ...s } = «o('b', { q: 3 })»; r = [p, s.q]; }")]
    [InlineData("let z = 0; const q = {}; with (q) { [z = «t((q.z = 5, 1))»] = «list('s', [])»; } r = [z, q];")]
    [InlineData("const q = {}; with (q) { for (var [z = «t((q.z = 5, 1))»] of «list('s', [[]])»); } r = [z, q];")]
    [InlineData("{ let x = 0, y; const f = () => [x, y]; x = «t(1)»; y = x = «t(x + 1)»; r = f(); }")]
    [InlineData("switch (1) { case 1: let x; const f = () => x; x = «t(1)»; r = f(); }")]
    [InlineData("const f = []; for (let i = 0; i < 2; i = «t(i + 1)») { f.push(() => i); i = «t(i)»; } r = f.map(g => g());")]
    [InlineData("const f = []; for (let a of «list('s', [1, 2])») { f.push(() => a); a = «t(a + 1)»; } r = f.map(g => g());")]
    [InlineData("try { throw 1; } catch (e) { const f = () => e; e = «t(2)»; r = f(); }")]

    // Loops
    [InlineData("for (let i = «t(0)»; i < «t(2)»; i += «t(1)») { r = (r ?? '') + i + «t('b')»; }")]
    [InlineData("for (let i = 0; i < 3; i++) { if («t(i === 1)») continue; r = (r ?? '') + i; if («t(i)» === 2) break; }")]
    [InlineData("const f = []; for (let i = 0, n = «t(2)»; i < n; i++) { f.push(() => i); «t('b')»; } r = f.map(g => g());")]
    [InlineData("let i = 0; while (i < «t(2)») { i += «t(1)»; r = (r ?? '') + «t('b')»; }")]
    [InlineData("let i = 0; do { i += «t(1)»; if («t(i === 1)») continue; r = «t(i)»; } while (i < «t(3)»);")]
    [InlineData("for (const k in «o('s', { a: 1, b: 2 })») { r = (r ?? '') + k + «t('x')»; }")]
    [InlineData("const q = {}; for («o('u', q)»[«key('k', 'a')»] in «o('s', { x: 1, y: 2 })») «t('b')»; r = q;")]
    [InlineData("try { for (var a = «t(1)» in «o('s', { x: 1 })») «t('b')»; } finally { say(String(a)); } r = a;")]
    [InlineData("for (const a of «list('s', [1, 2, 3])») { if («t(a === 2)») continue; r = (r ?? '') + a + «t('x')»; }")]
    [InlineData("for (const a of «t([1, 2, 3], 's')») { if («t(a === 2)») break; r = a; }")]
    [InlineData("for (const [a = «t(1)»] of «list('s', [[], [2], []])») { if (a === 2) break; r = a; }")]
    [InlineData("const q = {}; for («o('u', q)»[«key('k', 'a')»] of «list('s', [1, 2])») «t('b')»; r = q;")]
    [InlineData("const q = {}; for («o('u', q)».a of «list('s', [1, 2, 3, 4])») { if («t(q.a === 1)») continue; r = q.a; if («t(q.a === 3)») break; }")]
    [InlineData("const q = {}; for («o('u', q)»[«key('k', 'a')»] of «list('s', [1, 2])») return «t(q.a)»;")]
    [InlineData("const q = {}; for ({ x: «o('u', q)».p = «t(1)» } of «list('s', [{}, { x: 2 }])») «t('b')»; r = q;")]
    [InlineData("outer: for (const a of «list('s', [1, 2])») { for (const b of «list('n', [3, 4])») { if («t(b === 4)») continue outer; r = a + b; } }")]
    [InlineData("for await (const a of «list('s', [1, 2, 3])») { if («t(a === 3)») break; r = (r ?? '') + a + «t('x')»; }")]
    [InlineData("const q = {}; for await («o('u', q)»[«key('k', 'a')»] of «list('s', [1, 2])») «t('b')»; r = q;")]
    [InlineData("for await (const { a = «t(1)», ...b } of «list('s', [{}, { a: 2, c: 3 }])») { r = [a, b, «t('x')»]; }")]

    // An operand that is all a statement evaluates before it runs something else. What it runs next is a call or an
    // assignment that cannot suspend, so only the statement itself can keep it from running too early.
    [InlineData("let i = 0, a = 0; while («t(i < 2)») { say('b'); a = a + 5; i++; } r = [i, a];")]
    [InlineData("let i = 0, a = 0; while («t(i < 3)») { i++; if (a++ > 0) break; } r = [i, a];")]
    [InlineData("let a = 0; while («t(true)») if (a++ > 2) break; r = a;")]
    [InlineData("let a = 0; while («t(false)») { say('b'); a = a + 5; } r = a;")]
    [InlineData("let i = 0, a = 0; do { say('b'); a = a + 5; } while («t(++i < 3)»); r = [i, a];")]
    [InlineData("let i = 0, a = 0; for (; «t(i < 2)»; i++) { say('b'); a = a + 5; } r = [i, a];")]
    [InlineData("let i = 0, a = 0; for («t(1)»; i < 2; «t(i++)») { say('b'); a = a + 5; } r = [i, a];")]
    [InlineData("let a = 0; for (const k in «o('s', { x: 1 })») { say(k); a = a + 5; } for (const k of «list('l', [1])») { say('b'); a = a + 5; } r = a;")]
    [InlineData("let a = 0; if («t(true)») { say('yes'); a = a + 5; } else { say('no'); a = a + 7; } r = a;")]
    [InlineData("let a = 0; if («t(false)») { say('yes'); a = a + 5; } else { say('no'); a = a + 7; } r = a;")]
    [InlineData("let a = 0; switch («t(1)») { case t(2): a = 9; } r = a;")]
    [InlineData("let a = 0; switch («t(5)») { case t(2): r = 'two'; break; case (a = a + 5): r = 'five'; break; default: r = 'none'; } r = [r, a];")]
    [InlineData("let a = 2; switch («t(false)») { case a++ > 2: r = 'first'; case t(true): r = 'second'; break; default: a = a + 5; } r = [r, a];")]
    [InlineData("let a = 0; switch («t(9)») { case a++: let x = 1; default: x = t(2); r = () => x; } r = [r(), a];")]
    [InlineData("let a = 0; with («o('s', { p: 1 })») { say('b'); a = p + 5; p = a; } r = a;")]
    [InlineData("let a = 0; class C extends «t(Object, 'B')» { static [(a = a + 5, t('x'))]() {} static { say('block'); } } r = [names(C), a];")]
    [InlineData("let a = 0; r = «fn('tag', 1)»`x${a = a + 5}y${t(2)}`; r = [r, a];")]
    [InlineData("return «t(1)»;")]
    [InlineData("throw «t('e')»;")]
    [InlineData("try { throw «t('e')»; } catch (e) { say('caught'); r = e; }")]

    // try and using
    [InlineData("try { r = «t(1)»; throw «t('e')»; } catch (e) { r = e + «t('c')»; } finally { r += «t('f')»; }")]
    [InlineData("try { return «t(1)»; } finally { «t('f')»; say('end'); }")]
    [InlineData("try { null.x; } catch ({ name = «t(1)», [«key('k', 'nothing')»]: m = «t(2)» }) { r = [name, m, «t(3)»]; }")]
    [InlineData("for (const a of «list('s', [1, 2])») { try { «t('b')»; } finally { «t('f')»; break; } }")]
    [InlineData("for (const a of [1, 2]) { try { if («t(a === 1)») continue; r = «t(a)»; } finally { «t('f')»; } }")]
    [InlineData("for (const a of «list('s', [1, 2])») { try { throw «t(a)»; } catch (e) { if («t(e === 1)») continue; return e; } finally { «t('f')»; } }")]
    [InlineData("{ using a = «res('a')», b = «res('b')»; r = «t(1)»; }")]
    [InlineData("for (using a of [«res('a')», «res('b')»]) { «t(1)»; }")]
    [InlineData("for (using a = «res('a')»; «t(!r)»; r = «t(1)») { «t(2)»; }")]
    [InlineData("for (await using a of [«res('a')», «res('b')»]) { «t(1)»; }")]
    [InlineData("{ await using a = «res('a')», b = «res('b')»; r = «t(1)»; }")]
    public void AnOperandThatSuspendsKeepsWhatIsAlreadyEvaluated(string body)
    {
        var engine = new Engine();
        engine.Modules.Add("nothing", "");
        engine.Execute(Harness);
        engine.SetValue("body", body);

        engine.Evaluate("differences(body)").UnwrapIfPromise(TestBudgets.WedgeCeiling).AsString().Should().BeEmpty();
    }

    /// <summary>
    /// What a statement runs after an operand that suspends, where it calls a function by an outer name and assigns
    /// to a local of a frame with slots. The harness above hands its functions over in a parameter, which keeps
    /// both off the lanes they take here. A module takes part, whose body suspends as an async function's does.
    /// </summary>
    [Theory]
    [InlineData("let i = 0; while («t(i < 2)») { t('b'); a = a + 5; i++; }")]
    [InlineData("let i = 0; while («t(true)») if (i++ > 2) break; a = i;")]
    [InlineData("while («t(false)») { t('b'); a = a + 5; }")]
    [InlineData("let i = 0; do { t('b'); a = a + 5; } while («t(++i < 3)»);")]
    [InlineData("for (let i = 0; «t(i < 2)»; i++) { t('b'); a = a + 5; }")]
    [InlineData("if («t(true)») { t('yes'); a = a + 5; } else a = a + 7; if («t(false)») a = a + 5; else { t('no'); a = a + 7; }")]
    [InlineData("switch («t(1)») { case t(2): a = 9; }")]
    [InlineData("switch («t(5)») { case t(2): a = 9; break; case (a = a + 5): t('five'); }")]
    [InlineData("switch («t(false)») { case a++ > 0: t('first'); case t(true): t('second'); break; default: a = a + 5; }")]
    [InlineData("for (const k in «t({ x: 1 })») { t(k); a = a + 5; } for (const k of «t([1])») { t(k); a = a + 5; }")]
    [InlineData("class C extends «t(Object)» { static [(a = a + 5, t('x'))]() {} static { t('block'); } }")]
    [InlineData("try { throw «t('e')»; } catch (e) { t('caught'); a = a + 5; }")]
    public void WhatFollowsAnOperandThatSuspendsRunsOnce(string body)
    {
        var rounds = $"for (let round = 0; round < 3; round++) {{ {body} log.push(a); }}";
        CompareModules(rounds);

        var engine = new Engine();
        engine.Execute(Log);
        string Run(string function, string open)
        {
            return engine.Evaluate($$"""
                (async () => {
                  const start = {{function}}() { let a = 0; {{Fill(rounds, open)}} };
                  log.length = 0;
                  for (let pass = 0; pass < 2; pass++) {
                    const it = start();
                    if (!it?.next) await it;
                    else for (let s = await it.next(); !s.done;) s = await it.next(s.value);
                    log.push('end');
                  }
                  return log.join();
                })()
                """).UnwrapIfPromise(TestBudgets.WedgeCeiling).AsString();
        }

        var expected = Run("function", "(");
        Run("async function", "(await ").Should().Be(expected);
        Run("function*", "(yield ").Should().Be(expected);
        Run("async function*", "(await ").Should().Be(expected);
        Run("async function*", "(yield ").Should().Be(expected);
    }

    [Theory]
    [InlineData("export default «t(1)»; t('b'); a = a + 5;")]
    [InlineData("export default (a = a + «t(5)»); t(a);")]
    [InlineData("export default class extends «t(Object)» { static [(a = a + 5, t('x'))]() {} }; t('b');")]
    public void AnExportedDefaultThatSuspendsKeepsWhatIsAlreadyEvaluated(string body)
    {
        CompareModules(body);
    }

    private const string Log = "const log = [], t = x => { if (log.push(typeof x === 'object' ? 'object' : String(x)) > 200) throw new Error('endless'); return x; };";

    private static string Fill(string body, string open) => body.Replace("«", open).Replace("»", ")");

    private static void CompareModules(string body)
    {
        var engine = new Engine();
        string Run(string name, string open)
        {
            engine.Modules.Add(name, $"{Log} export {{ log }}; let a = 0; {Fill(body, open)} log.push('end', a);");
            return string.Join(", ", engine.Modules.Import(name).Get("log").AsArray());
        }

        var expected = Run("plain", "(");
        expected.Should().Contain("end");
        Run("first", "(await ").Should().Be(expected);
        Run("second", "(await ").Should().Be(expected);
    }

    private const string Harness = """
        // What a yield hands out. The driver sends the value back, so a handler that takes what was handed out for
        // the result of the yield is seen.
        class Held { constructor(value) { this.value = value; } }
        // A held value that tells the driver to end the activation there instead.
        class Ending { constructor(end) { this.end = end; } }

        // What a case can use. Every activation has its own log.
        function helpers() {
          const log = [];
          // The limit makes a case that starts over again and again fail instead of hang.
          const say = text => { if (log.push(text) > 1000) throw new Error('endless'); };
          // An object that logs what is done to it. Nothing here is a thenable, so an await reads only 'then'.
          const watch = (name, target) => new Proxy(target, {
            get(x, k) { if (k === 'then') return undefined; say(`get ${name}.${String(k)}`); return Reflect.get(x, k); },
            set(x, k, v) { say(`set ${name}.${String(k)} = ${show(v)}`); return Reflect.set(x, k, v); },
            // Inside `with`, the helpers are looked up here too; the case did not ask for that.
            has(x, k) { if (!(k in c)) say(`has ${name}.${String(k)}`); return Reflect.has(x, k); },
            deleteProperty(x, k) { say(`delete ${name}.${String(k)}`); return Reflect.deleteProperty(x, k); },
            ownKeys(x) { say(`keys ${name}`); return Reflect.ownKeys(x); },
          });
          const c = {
            log, say,
            // A value; its name is logged when the operand is evaluated.
            t: (value, name = String(value)) => { say(name); return value; },
            o: (name, target) => { say(name); return watch(name, target); },
            // A property key and a number that log their conversion.
            key: (name, text) => { say(name); return { toString() { say(`${name} to key`); return text; } }; },
            num: (name, number) => { say(name); return { valueOf() { say(`${name} to number`); return number; } }; },
            // A function that logs its arguments.
            fn: (name, result) => { say(name); return function (...args) { say(`${name}(${args.map(a => typeof a === 'object' ? 'object' : show(a))})`); return result; }; },
            // An iterable that logs each step and its close.
            list: (name, values) => {
              say(name);
              return {
                [Symbol.iterator]() {
                  let i = 0;
                  say(`iterate ${name}`);
                  return {
                    next() { say(`next ${name}`); return i < values.length ? { value: values[i++], done: false } : { value: undefined, done: true }; },
                    return() { say(`close ${name}`); return {}; },
                  };
                },
              };
            },
            res: name => { say(name); return { [Symbol.dispose]() { say(`dispose ${name}`); } }; },
            names: C => [Object.getOwnPropertyNames(C), Object.getOwnPropertyNames(C.prototype)],
            // How an operand ends when it does not produce its value.
            fail: value => { throw new RangeError('failed'); },
            reject: value => Promise.reject(new RangeError('failed')),
            fault: value => new Ending(it => it.throw(new RangeError('failed'))),
            leave: value => new Ending(it => it.return('left')),
            // Marks a value of a round that fails later, so that it shows when the next round still uses it.
            early: value => typeof value === 'number' ? value + 10 : value !== null && /object|function/.test(typeof value) ? watch('early', value) : value,
            hold: value => new Held(value),
            one: function* (value) { return yield new Held(value); },
            oneAsync: async function* (value) { return yield new Held(value); },
          };
          return c;
        }

        function show(value) {
          return JSON.stringify(value, (_, x) => typeof x === 'function' ? 'function' : typeof x === 'symbol' || x === undefined ? String(x) : x);
        }

        class Base {
          constructor(c) { this.c = c; }
          m(...args) { this.c.say(`super.m(${args})`); return args.length; }
          get p() { this.c.say('get super.p'); return 1; }
          set p(value) { this.c.say(`set super.p = ${value}`); }
        }

        // The case as a method, with `wrap` around its operands. Some cases exist in sloppy code only.
        function build(body, prefix, wrap, catches) {
          let i = 0;
          const code = body.replace(/«(.*?)»/g, (_, operand) => wrap(operand, i++));
          const run = `${prefix}run({ ${Object.keys(helpers())} }) {
            const results = [];
            for (let round = 0; round < 2; round++) { let r; ${catches ? `try { ${code}\n } catch (e) { r = String(e); }` : code}
              results.push(r); }
            return results;
          }`;
          return (0, eval)(/\bwith \(|for \(var \w+ =/.test(body)
            ? `(function () { return { ${run} }; })`
            : `(class extends Base { #x = 1; #m(...args) { this.c.say('#m(' + args + ')'); return args.length; } ${run} })`);
        }

        function start(Host) {
          const c = helpers();
          const run = { log: c.log, it: undefined, outcome: 'unfinished' };
          run.settle = (how, value) => { const log = c.log.join(', '); run.outcome = `${how} ${value instanceof Error ? value : show(value)} | ${log}`; };
          try { run.it = new Host(c).run(c); } catch (e) { run.settle('threw', e); }
          return run;
        }

        function resume(run, last) {
          if (last === undefined) return run.it.next();
          const { value } = last.value;
          return value instanceof Ending ? value.end(run.it) : run.it.next(value);
        }

        const drivers = {
          plain(runs) { for (const run of runs) if (run.it) run.settle('returned', run.it); },
          async promise(runs) { await Promise.all(runs.map(run => run.it.then(v => run.settle('returned', v), e => run.settle('threw', e)))); },
          generator(runs) {
            const last = [];
            for (let step = 0; step < 200; step++) runs.forEach((run, i) => {
              if (last[i]?.done) return;
              try { last[i] = resume(run, last[i]); if (last[i].done) run.settle('returned', last[i].value); }
              catch (e) { last[i] = { done: true }; run.settle('threw', e); }
            });
          },
          async asyncGenerator(runs) {
            const last = [];
            for (let step = 0; step < 200 && !(last[0]?.done && last[1]?.done); step++) for (const [i, run] of runs.entries()) {
              if (last[i]?.done) continue;
              try { last[i] = await resume(run, last[i]); if (last[i].done) run.settle('returned', last[i].value); }
              catch (e) { last[i] = { done: true }; run.settle('threw', e); }
            }
          },
        };

        async function outcomes(driver, Host) {
          const runs = [start(Host), start(Host)];
          await drivers[driver](runs);
          return runs.map(run => run.outcome);
        }

        async function differences(body) {
          const needsAsync = /\bawait\b/.test(body);
          const count = body.match(/«/g).length;
          const plain = needsAsync ? ['promise', 'async '] : ['plain', ''];
          const awaited = x => `(await ${x})`, yielded = x => `(yield hold(${x}))`;
          const frames = [
            { name: 'async function, await', driver: 'promise', prefix: 'async ', suspend: awaited, fail: 'reject' },
            { name: 'async generator, await', driver: 'asyncGenerator', prefix: 'async *', suspend: awaited, fail: 'reject' },
            { name: 'async generator, yield', driver: 'asyncGenerator', prefix: 'async *', suspend: yielded, fail: 'fault' },
            { name: 'async generator, yield*', driver: 'asyncGenerator', prefix: 'async *', suspend: x => `(yield* oneAsync(${x}))`, fail: 'fault' },
          ];
          if (!needsAsync) frames.push(
            { name: 'generator, yield', driver: 'generator', prefix: '*', suspend: yielded, fail: 'fault' },
            { name: 'generator, yield of a yield', driver: 'generator', prefix: '*', suspend: x => yielded(yielded(x)), fail: 'fault' },
            { name: 'generator, yield*', driver: 'generator', prefix: '*', suspend: x => `(yield* one(${x}))`, fail: 'fault' });
          const expression = /^r = ([^;]*);$/.exec(body)?.[1];
          if (expression) frames.push(
            { name: 'async arrow, await', driver: 'promise', prefix: 'async ', suspend: awaited, fail: 'reject', body: `r = await (async () => (${expression}))();` });

          const found = [];
          const positions = [...Array(count).keys()];
          const baseline = async (wrap, catches) => (await outcomes(plain[0], build(body, plain[1], wrap, catches)))[0];
          const compare = async (what, frame, expected, wrap, catches) => {
            const actual = await outcomes(frame.driver, build(frame.body ?? body, frame.prefix, wrap, catches));
            for (const outcome of new Set(actual)) if (outcome !== expected) found.push(`${frame.name}, ${what}\n  expected ${expected}\n  actual   ${outcome}`);
          };
          // Wraps the operand at one position, and the others in another way.
          const only = (at, wrap, others = x => `(${x})`) => (x, i) => i === at ? wrap(x) : others(x);

          const completes = await baseline(only());
          for (const frame of frames) {
            await compare('all operands', frame, completes, frame.suspend);
            for (const at of positions) await compare(`operand ${at}`, frame, completes, only(at, frame.suspend));
          }

          for (const at of positions) {
            const fails = await baseline(only(at, x => `(fail(${x}))`));
            const firstRound = (end, wrap) => only(at, x => wrap(`(round ? ${x} : ${end}(${x}))`), x => wrap(`(round ? ${x} : early(${x}))`));
            const failsOnce = await baseline(firstRound('fail', x => x), true);
            for (const frame of frames) {
              await compare(`operand ${at} throws`, frame, fails, only(at, x => frame.suspend(`${frame.fail}(${x})`)));
              await compare(`operand ${at} throws in the first round`, frame, failsOnce, firstRound(frame.fail, frame.suspend), true);
              // A return() cleans up as a throw does, except that no catch sees it.
              if (frame.fail === 'fault' && !body.includes('catch')) {
                await compare(`return at operand ${at}`, frame, fails.replace(/^threw RangeError: failed/, 'returned "left"'), only(at, x => frame.suspend(`leave(${x})`)));
              }
            }
          }
          return found.join('\n');
        }
        """;
}
