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
/// function, a generator and an async generator. An async generator also takes turns between the two. The log
/// of every evaluation, conversion, property access and call has to be the same, and so does the result.
/// </para>
/// <para>
/// Each run also ends the operand with a rejection or <c>throw()</c>, which has to look like an operand that
/// throws, and with <c>return()</c>, which has to clean up like one. Two activations of the same function run in
/// turns, and each goes through the case twice, so state that is kept in the wrong place shows. In one more run an
/// operand fails in the first round only and the error is caught. The numbers and objects of that round are
/// marked, so state that the failure left behind shows in the second round.
/// </para>
/// <para>
/// To cover a new handler, add a case. <c>Harness</c> says what the helpers of a case do. Not covered here is
/// <c>super(…)</c>, which only an async arrow function in a constructor can suspend.
/// </para>
/// </remarks>
public class SuspensionAtEveryOperandTests
{
    // Operators
    [TestCase("r = «t(1)» + «t(2)»;")]
    [TestCase("r = «t(1)» + «t(2)» * «t(3)» - «t(4)»;")]
    [TestCase("r = «t('x')» + «num('b', 1)» + «t('y')»;")]
    [TestCase("r = «num('a', 5)» < «num('b', 7)»;")]
    [TestCase("r = «num('a', 5)» >= «num('b', 7)»;")]
    [TestCase("r = «num('a', 2)» ** «num('b', 3)»;")]
    [TestCase("r = «num('a', 6)» & «num('b', 3)» | «t(8)» << «t(1)»;")]
    [TestCase("r = «num('a', 1)» == «t(1)»;")]
    [TestCase("r = «t(1)» !== «t(2)»;")]
    [TestCase("r = «key('k', 'p')» in «o('b', { p: 1 })»;")]
    [TestCase("r = «t([], 'a')» instanceof «o('C', Array)»;")]
    [TestCase("r = #x in «t(this, 'this')»;")]
    [TestCase("r = «t(0)» || «t(2)»;")]
    [TestCase("r = «t(0)» && «t(2)» || «t(3)»;")]
    [TestCase("r = «t(null)» ?? «t(2)»;")]
    [TestCase("r = «t(true)» ? «t(1)» : «t(2)»;")]
    [TestCase("r = «t(1)» + («t(0)» ? «t(2)» : «t(3)»);")]
    [TestCase("r = [-«num('a', 1)», +«num('b', 2)», ~«num('c', 3)», !«t(0)», typeof «t('s')», void «t(4)»];")]
    [TestCase("r = [delete «o('a', { p: 1 })».p, delete «o('b', { q: 1 })»[«key('k', 'q')»]];")]
    [TestCase("r = («t(1)», «t(2)», «t(3)»);")]
    [TestCase("r = typeof «t('s')» === 'string' && «t(3)» % 2 === 1 && «t('a')» < 'b';")]

    // Lanes over names and constants, beside operands that suspend and change those names
    [TestCase("let x = 1, n = 3; r = [x < n, x < 2, «t((x = 5, 1))», x < n, x >= 5, «t((n = 9, 2))», x <= n, n !== 9];")]
    [TestCase("let x = 1, a = [7, 8]; r = [x < a.length, «t((x = 2, 1))», x < a.length, «t((a = 'xyz', 2))», x < a.length];")]
    [TestCase("let x = 7; r = [x % 3 === 1, x % 3, «t((x = 8, 1))», x % 3 === 1, x % 3 != 1, «t((x = 10, 2))», x % 3 == 1];")]
    [TestCase("let x = 6, y = 3; r = [x & y, x | 8, «t((x = 5, 1))», x ^ y, x << 1, «t((y = 1, 2))», x >>> y];")]
    [TestCase("let x = 6, y = 4; r = [x - y, x * y, «t((x = 9, 1))», x / 2, 2 - x, «t((y = 7, 2))», x % y, x + y];")]
    [TestCase("let x = 6, y = 4; r = x * y + «t((x = 1, 1))» - (x - y) * «t((y = 2, 3))» + (x | y);")]
    [TestCase("let x = 1; r = x + 1 + «t((x = 5, 1))» + (x + 1) + «t((x = 7, 2))» + x;")]
    [TestCase("let x = 1; r = «fn('f', 1)»(x < 10, x + 1, «t((x = 20, 1))», x < 10, x + 1, «t((x = 5, 2))», x % 2 === 1, x & 4);")]
    [TestCase("let x = 1; r = `${x + 1}${«t((x = 5, 1))»}${x < 2}${«t((x = 8, 2))»}${x & 12}`;")]
    [TestCase("let x = 1, a = x + 1, b = «t((x = 5, 2))», c = x * b, d = x < «t((a = 9, 3))», e = x < a; r = [a, b, c, d, e];")]
    [TestCase("let x = 1, y = 2; if (x < y && «t((x = 3, true))» && x > y) r = x % 2 === 1 ? «t((x = 4, 1))» + x * y : 'no'; else r = 'else';")]
    [TestCase("let x = 1, y = 2; if (x > y) r = 'no'; else if (x % 2 === 1) { «t((x = 2, 1))»; if (x % 2 === 0) r = x ^ y; }")]
    [TestCase("let x = 0, n = 4; while (x < n) { if (x % 2 === 1) «t((n = 3, 1))»; x = x + 1; r = (r ?? 0) + x * «t(n)»; }")]
    [TestCase("let x, n = 3; for (x = 0; x < n; x = x + 1) { r = (r ?? 0) + x * n; «t((n = 2, 1))»; r += x - n; }")]
    [TestCase("let x = 0, n = 5; do { «t((n = n - 1, x))»; x = x + 1; r = x ^ n; } while (x < n);")]
    [TestCase("let x = 2, y = 3, s = 1; s += x * y + «t((x = 4, 1))»; s -= x - y; s *= «t((y = 2, 5))»; s += x * y; r = s;")]
    [TestCase("let x = 2, y = 3; const m = [[1, 2], [3, 4]], q = {}; q[«t((x = 5, 'p'))»] = m[0][1] * x + m[1][0] * y - x * y; r = [q.p, «t((y = 7, 1))», q.p = x * y + y * 2, q];")]
    [TestCase("let x = 2, y = 1; const m = [[1, 2], [3, 4]]; r = [m[x - 1][y] = m[0][y] * x + x * 3, «t((x = 1, m[0][1] = 9))», m[0][0] = m[0][y] * x + m[x][0] * 3, m];")]

    // Assignment and update
    [TestCase("r = [«o('a', { p: 1 })».p++, --«o('b', { q: 5 })»[«key('k', 'q')»]];")]
    [TestCase("const q = {}; «o('a', q)».p = «t(1)»; «o('b', q)»[«key('k', 'z')»] = «t(2)»; r = q;")]
    [TestCase("let x = 1, y; y = x = «t(2)»; r = [x, y];")]
    [TestCase("let x = 1; x += «t(2)»; x = x * «t(5)»; x -= «t(1)» * «t(2)»; r = x;")]
    [TestCase("let s = 'a'; s += «t('b')»; s += «t('c')» + «t('d')»; s = s + «t('e')»; r = s;")]
    [TestCase("let s = 'a', i = 5; s += 'b'; s += `<${i}${«t(1.5)»}${i}>`; s += i; s += «t(2)»; s += `${«t('c')»}${i}`; r = s;")]
    [TestCase("let s = 'a', i = 5; s = s + 'b'; s = s + «t(1.5)»; s = `${s}<${i}${«t((s = 'z', 2))»}>`; s = s + i; s = `${s}${i}`; r = s;")]
    [TestCase("const q = { p: 1 }; «o('a', q)».p += «t(2)»; «o('b', q)»[«key('k', 'p')»] **= «num('n', 2)»; r = q;")]
    [TestCase("const q = { p: 0, n: null }; «o('a', q)».p ||= «t(2)»; «o('b', q)»[«key('k', 'n')»] ??= «t(3)»; «o('c', q)».p &&= «t(4)»; r = q;")]
    [TestCase("const q = { p: 1 }; «o('a', q)».p ||= «t(2)»; «o('b', q)»[«key('k', 'p')»] ??= «t(3)»; r = q;")]
    [TestCase("let f = 0; f ||= «t(1)»; f &&= «t(2)»; f ??= «t(3)»; r = f;")]
    [TestCase("const a = [1, 2, 3]; a[«t(0)»] = «t(5)»; a[«t(1)»]++; a[«t(2)»] += «t(1)»; a[a.length] = «t(9)»; r = a;")]
    [TestCase("«t(this, 'this')».#x = «t(5)»; r = this.#x + «t(1)»; «t(this, 'this')».#x += «t(2)»; r += this.#x;")]
    [TestCase("r = [«t(this, 'this')».#x++, --«t(this, 'this')».#x, this.#x++, «t(3)», ++this.#x];")]
    [TestCase("«t(this, 'this')».#x &&= «t(null)»; «t(this, 'this')».#x ??= «t(0)»; «t(this, 'this')».#x ||= «t(7)»; r = this.#x;")]
    [TestCase("this.#x = 4; this.#x += «t(2)»; this.#x -= 1; this.#x ??= «t(8)»; r = [this.#x, «t(3)», this.#x = this.#x * 2 + 3 * 4];")]
    [TestCase("this.#x = «t(this, 'this')»; «t(1)»; r = [this.#x.#x.#x === this, this.#x.#m(«t(2)»), «t(this, 'this')».#x.#m(3)];")]
    [TestCase("super.p = «t(1)»; super[«key('k', 'p')»] = «t(2)»; r = super[«key('l', 'p')»] + «t(3)»; super.p += «t(4)»;")]

    // Members and calls
    [TestCase("r = [«o('a', { p: 1 })».p, «o('b', { q: 2 })»[«key('k', 'q')»], «t([7, 8], 'c')»[«t(1)»]];")]
    [TestCase("r = [«t(null)»?.p, «o('a', { p: 1 })»?.[«key('k', 'p')»], «t(null)»?.[«t('p')»].q(«t(1)»)];")]
    [TestCase("r = «fn('f', 1)»(«t(1)», «t(2)»);")]
    [TestCase("r = «fn('f', 1)»(«t(1)», ...«list('s', [2, 3])», «t(4)», ...«t([5], 'u')»);")]
    [TestCase("r = «o('a', { m(x) { return x; } })».m(«t(1)») + «o('b', { m(x) { return x; } })»[«key('k', 'm')»](«t(2)»);")]
    [TestCase("r = [«o('a', { m: undefined })».m?.(«t(1)»), «o('b', { m() { return 2; } })»?.m?.(«t(2)»)];")]
    [TestCase("const a = o('a', { m(x) { return a; } }); a.m(«t(1)»).m(«t(2)»).m(«t(3)», «t(4)»);")]
    [TestCase("r = new («fn('K')»)(«t(1)», ...«list('s', [2])», «t(3)») instanceof Object;")]
    [TestCase("r = [this.#m(«t(1)», «t(2)»), «t(this, 'this')».#m(«t(3)»), «t(this, 'this')»?.#m(...«list('s', [4])»)];")]
    [TestCase("r = [«t(this, 'this')».#m(), this.#m(1), «t(2)», this.#m(3, 4), «t(this, 'this')».#m(5, 6, 7, 8, 9)];")]
    [TestCase("r = super.m(«t(1)», «t(2)») + super[«key('k', 'm')»](«t(3)»);")]
    [TestCase("r = eval(«t('1 + 1')») + «t(1)»;")]
    [TestCase("r = Math.max(«t(1)», «t(3)», Math.min(«t(2)», «t(9)»));")]
    [TestCase("r = [«t(1)», 2].map(x => x + 1).concat(«t([3])»).join(«t('-')»);")]
    [TestCase("r = typeof import(«key('k', 'nothing')», «o('w', {})»).then(null, () => 0);")]
    [TestCase("r = await «t(1)» + await «t(2)»;")]

    // Literals and templates
    [TestCase("r = [«t(1)», , «t(2)», ...«list('s', [3, 4])», «t(5)»];")]
    [TestCase("r = { a: «t(1)», [«key('k', 'b')»]: «t(2)», ...«o('s', { c: 3 })», a2: «t(4)» };")]
    [TestCase("r = Object.getOwnPropertyNames({ [«key('a', 'x')»]() {}, get [«key('b', 'y')»]() { return 1; }, set [«key('c', 'z')»](v) {}, w: «t(1)» });")]
    [TestCase("r = Object.getOwnPropertyNames({ *[«key('a', 'x')»]() {}, async [«key('b', 'y')»]() {}, async *[«key('c', 'z')»]() {} });")]
    [TestCase("r = { a: { b: «t(1)», c: [«t(2)», { d: «t(3)» }] }, e: «t(4)» };")]
    [TestCase("r = `${«key('a', 'x')»}-${«t(1)»}-${«num('b', 2)»}`;")]
    [TestCase("r = «fn('tag', 1)»`x${«t(1)»}y${«t(2)»}`;")]
    [TestCase("r = «o('a', { tag() { return 1; } })».tag`x${«t(1)»}y${«t(2)»}`;")]

    // Classes
    [TestCase("const C = class extends «t(Object, 'B')» { [«key('a', 'x')»]() {} static [«key('b', 'y')»] = 1; get [«key('c', 'z')»]() { return 1; } }; r = names(C);")]
    [TestCase("class D { static [«key('a', 'x')»]() {} [«key('b', 'y')»] = 1; static { say('block'); } } r = names(D);")]
    [TestCase("@«fn('d')» class E { @«fn('e')» static [«key('a', 'x')»]() {} @«fn('g')» static [«key('b', 'y')»] = 1; @«fn('h')» accessor [«key('c', 'z')»] = 2; } r = names(E);")]

    [TestCase("class F { *[«key('a', 'x')»]() {} static async [«key('b', 'y')»]() {} async *[«key('c', 'z')»]() {} } r = names(F);")]

    // Destructuring
    [TestCase("const { [«key('k', 'a')»]: a = «t(1)», b: { c = «t(2)» } = «o('d', {})», ...rest } = «o('s', { z: 3 })»; r = [a, c, rest];")]
    [TestCase("let [a = «t(1)», , b = «t(2)», ...[c = «t(3)»]] = «list('s', [undefined, 5])»; r = [a, b, c];")]
    [TestCase("const [{ a = «t(1)» }, [b = «t(2)»] = «list('d', [])»] = «t([{}], 's')»; r = [a, b];")]
    [TestCase("const q = {}; ({ [«key('k', 'a')»]: «o('u', q)»[«key('m', 'x')»] = «t(1)», ...«o('v', q)».rest } = «o('s', { z: 3 })»); r = q;")]
    [TestCase("const q = {}; [«o('u', q)».a = «t(1)», «o('v', q)»[«key('m', 'b')»], ...«o('w', q)».c] = «list('s', [undefined, 2, 3, 4])»; r = q;")]
    [TestCase("let a, b; r = ([a = «t(1)», { b = «t(2)» }] = «t([undefined, {}], 's')»); r = [a, b];")]
    [TestCase("const q = { a: 1, b: 2 }; [q[«t('a')»], q[«t('b')»]] = [q.b, «t(q.a)»]; r = q;")]
    [TestCase("let [a = «t(1)», , ...[b, c = «t(2)»]] = new Set([undefined, 5, «t(6)»]); r = [a, b, c];")]
    [TestCase("const q = {}; [«o('u', q)».a, , ...«o('v', q)».b] = new Map([[1, 2], [3, 4], [5, «t(6)»], [7, 8]]).values(); r = q;")]

    [TestCase("var { a = «t(1)», [«key('k', 'b')»]: [b = «t(2)»] = «list('d', [])» } = «o('s', {})»; r = [a, b];")]
    [TestCase("let a, b, c; ({ a = «t(1)», [«key('k', 'x')»]: { b = «t(2)» } = «o('d', {})», ...c } = «o('s', { z: 3 })»); r = [a, b, c];")]
    [TestCase("let a, b, c; [a = «t(1)», [b] = «list('d', [4])», ...c] = «list('s', [undefined, undefined, 5])»; r = [a, b, c];")]
    [TestCase("const { f = «t(0)» || function () {}, g = () => {}, h = class {} } = «o('s', {})», [i = function () {}, j = «t(1)»] = «list('l', [])»; r = [f.name, g.name, h.name, i.name, j];")]
    [TestCase("const { a, b: { c }, d: [e] } = «o('s', { a: 1, b: { c: 2 }, d: [3] })», { f = «t(4)» } = {}; r = [a, c, e, f];")]
    [TestCase("try { throw «o('e', { p: 1 })»; } catch ({ [«key('k', 'p')»]: p, q = «t(2)», n: [s = «t(3)»] = «list('d', [])», ...rest }) { r = [p, q, s, rest]; }")]
    [TestCase("try { throw «list('e', [undefined, 2])»; } catch ([p = «t(1)», ...[q = «t(3)», v = «t(4)»]]) { r = [p, q, v]; }")]
    [TestCase("const q = {}; for ([«o('u', q)».a = «t(1)», ...«o('v', q)»[«key('k', 'b')»]] of «list('s', [[], [2, 3]])») «t('b')»; r = q;")]
    [TestCase("for (const { [«key('k', 'x')»]: a = «t(1)», ...b } of «list('s', [{ y: 2 }, { x: 3 }])») { r = [r, a, b, «t('b')»]; }")]
    [TestCase("for (const [a, b = «t(1)»] in «o('s', { x: 1, yz: 2 })») { r = [r, a, b, «t('b')»]; }")]

    // Declarations and jumps
    [TestCase("let a = «t(1)», b = a + «t(2)», c; var d = «t(3)», e = d + «t(4)»; r = [a, b, c, d, e];")]
    [TestCase("«t(1)»; { const a = «t(2)»; function f() { return a; } r = f() + «t(3)»; }")]
    [TestCase("{ class A {} const a = A, f = () => A; «t(1)»; r = a === f() && a === A; }")]
    [TestCase("return «t(1)» + «t(2)»;")]
    [TestCase("throw «t('e')» + «t('f')»;")]
    [TestCase("if («t(0)») r = «t(1)»; else if («t(2)») r = «t(3)»; else r = «t(4)»;")]
    [TestCase("switch («t(2)») { case «t(1)»: r = 'one'; break; case «t(2)»: r = «t('two')»; case «t(3)»: r += «t('x')»; break; default: r = 'none'; }")]
    [TestCase("switch («t(9)») { case «t(1)»: r = 'one'; default: r = «t('d')»; case «t(3)»: r += «t('x')»; }")]
    [TestCase("switch (1) { case 1: let x = «t(1)»; case 2: x += «t(2)»; const y = () => x; r = y() + «t(3)»; }")]
    [TestCase("switch («t(2)») { case «t(1)»: r = 'one'; break; case «t(2)»: let x = «t('two')»; r = (() => [x, round])(); }")]
    [TestCase("a: { b: { «t(1)»; if («t(1)») break a; r = 1; } r = 2; } r = [r, «t(3)»];")]

    // Names, looked up once and before the value
    [TestCase("with («o('a', { p: 1 })») { r = p + «t(2)»; p = «t(3)»; }")]
    [TestCase("with («o('a', { p: 1 })») { var p = «t(2)», v = p + «t(3)»; } r = v;")]
    [TestCase("let z = 0; const q = {}; with (q) { z = «t((q.z = 5, 1))»; } r = [z, q];")]
    [TestCase("let z = 0; const q = { z: 2 }; with (q) { z = «t((delete q.z, 1))»; } r = [z, q];")]
    [TestCase("const q = {}; with (q) { var z = «t((q.z = 5, 1))»; } r = [z, q];")]
    [TestCase("const q = {}; with (q) { for (var z = «t((q.z = 5, 1))» in {}); } r = [z, q];")]
    [TestCase("with («o('a', { p: 1, s: 2 })») { [p = «t(2)», ...s] = «list('s', [undefined, 3])»; r = [p, s]; }")]
    [TestCase("with («o('a', { p: 1, s: 2 })») { var { p = «t(2)», ...s } = «o('b', { q: 3 })»; r = [p, s.q]; }")]
    [TestCase("let z = 0; const q = {}; with (q) { [z = «t((q.z = 5, 1))»] = «list('s', [])»; } r = [z, q];")]
    [TestCase("const q = {}; with (q) { for (var [z = «t((q.z = 5, 1))»] of «list('s', [[]])»); } r = [z, q];")]
    [TestCase("{ let x = 0, y; const f = () => [x, y]; x = «t(1)»; y = x = «t(x + 1)»; r = f(); }")]
    [TestCase("switch (1) { case 1: let x; const f = () => x; x = «t(1)»; r = f(); }")]
    [TestCase("const f = []; for (let i = 0; i < 2; i = «t(i + 1)») { f.push(() => i); i = «t(i)»; } r = f.map(g => g());")]
    [TestCase("const f = []; for (let a of «list('s', [1, 2])») { f.push(() => a); a = «t(a + 1)»; } r = f.map(g => g());")]
    [TestCase("try { throw 1; } catch (e) { const f = () => e; e = «t(2)»; r = f(); }")]

    // Loops
    [TestCase("for (let i = «t(0)»; i < «t(2)»; i += «t(1)») { r = (r ?? '') + i + «t('b')»; }")]
    [TestCase("for (let i = 0; i < 3; i++) { if («t(i === 1)») continue; r = (r ?? '') + i; if («t(i)» === 2) break; }")]
    [TestCase("const f = []; for (let i = 0, n = «t(2)»; i < n; i++) { f.push(() => i); «t('b')»; } r = f.map(g => g());")]
    [TestCase("let i = 0; while (i < «t(2)») { i += «t(1)»; r = (r ?? '') + «t('b')»; }")]
    [TestCase("let i = 0; do { i += «t(1)»; if («t(i === 1)») continue; r = «t(i)»; } while (i < «t(3)»);")]
    [TestCase("for (const k in «o('s', { a: 1, b: 2 })») { r = (r ?? '') + k + «t('x')»; }")]
    [TestCase("const q = {}; for («o('u', q)»[«key('k', 'a')»] in «o('s', { x: 1, y: 2 })») «t('b')»; r = q;")]
    [TestCase("try { for (var a = «t(1)» in «o('s', { x: 1 })») «t('b')»; } finally { say(String(a)); } r = a;")]
    [TestCase("for (const a of «list('s', [1, 2, 3])») { if («t(a === 2)») continue; r = (r ?? '') + a + «t('x')»; }")]
    [TestCase("for (const a of «t([1, 2, 3], 's')») { if («t(a === 2)») break; r = a; }")]
    [TestCase("for (const [a = «t(1)»] of «list('s', [[], [2], []])») { if (a === 2) break; r = a; }")]
    [TestCase("const q = {}; for («o('u', q)»[«key('k', 'a')»] of «list('s', [1, 2])») «t('b')»; r = q;")]
    [TestCase("const q = {}; for («o('u', q)».a of «list('s', [1, 2, 3, 4])») { if («t(q.a === 1)») continue; r = q.a; if («t(q.a === 3)») break; }")]
    [TestCase("const q = {}; for («o('u', q)»[«key('k', 'a')»] of «list('s', [1, 2])») return «t(q.a)»;")]
    [TestCase("const q = {}; for ({ x: «o('u', q)».p = «t(1)» } of «list('s', [{}, { x: 2 }])») «t('b')»; r = q;")]
    [TestCase("outer: for (const a of «list('s', [1, 2])») { for (const b of «list('n', [3, 4])») { if («t(b === 4)») continue outer; r = a + b; } }")]
    [TestCase("for await (const a of «list('s', [1, 2, 3])») { if («t(a === 3)») break; r = (r ?? '') + a + «t('x')»; }")]
    [TestCase("const q = {}; for await («o('u', q)»[«key('k', 'a')»] of «list('s', [1, 2])») «t('b')»; r = q;")]
    [TestCase("for await (const { a = «t(1)», ...b } of «list('s', [{}, { a: 2, c: 3 }])») { r = [a, b, «t('x')»]; }")]

    // An operand that is all a statement evaluates before it runs something else. What it runs next is a call or an
    // assignment that cannot suspend, so only the statement itself can keep it from running too early.
    [TestCase("let i = 0, a = 0; while («t(i < 2)») { say('b'); a = a + 5; i++; } r = [i, a];")]
    [TestCase("let i = 0, a = 0; while («t(i < 3)») { i++; if (a++ > 0) break; } r = [i, a];")]
    [TestCase("let a = 0; while («t(true)») if (a++ > 2) break; r = a;")]
    [TestCase("let a = 0; while («t(false)») { say('b'); a = a + 5; } r = a;")]
    [TestCase("let i = 0, a = 0; do { say('b'); a = a + 5; } while («t(++i < 3)»); r = [i, a];")]
    [TestCase("let i = 0, a = 0; for (; «t(i < 2)»; i++) { say('b'); a = a + 5; } r = [i, a];")]
    [TestCase("let i = 0, a = 0; for («t(1)»; i < 2; «t(i++)») { say('b'); a = a + 5; } r = [i, a];")]
    [TestCase("let a = 0; for (const k in «o('s', { x: 1 })») { say(k); a = a + 5; } for (const k of «list('l', [1])») { say('b'); a = a + 5; } r = a;")]
    [TestCase("let a = 0; if («t(true)») { say('yes'); a = a + 5; } else { say('no'); a = a + 7; } r = a;")]
    [TestCase("let a = 0; if («t(false)») { say('yes'); a = a + 5; } else { say('no'); a = a + 7; } r = a;")]
    [TestCase("let a = 0; switch («t(1)») { case t(2): a = 9; } r = a;")]
    [TestCase("let a = 0; switch («t(5)») { case t(2): r = 'two'; break; case (a = a + 5): r = 'five'; break; default: r = 'none'; } r = [r, a];")]
    [TestCase("let a = 2; switch («t(false)») { case a++ > 2: r = 'first'; case t(true): r = 'second'; break; default: a = a + 5; } r = [r, a];")]
    [TestCase("let a = 0; switch («t(9)») { case a++: let x = 1; default: x = t(2); r = () => x; } r = [r(), a];")]
    [TestCase("let a = 0; with («o('s', { p: 1 })») { say('b'); a = p + 5; p = a; } r = a;")]
    [TestCase("let a = 0; class C extends «t(Object, 'B')» { static [(a = a + 5, t('x'))]() {} static { say('block'); } } r = [names(C), a];")]
    [TestCase("let a = 0; r = «fn('tag', 1)»`x${a = a + 5}y${t(2)}`; r = [r, a];")]
    [TestCase("return «t(1)»;")]
    [TestCase("throw «t('e')»;")]
    [TestCase("try { throw «t('e')»; } catch (e) { say('caught'); r = e; }")]

    // Operands that always complete, on both sides of one that suspends, in statements with one and with two of
    // those, and in every place a statement can stand
    [TestCase("r = t(1) + «t(2)» + t(3); r = [r, t(4), «t(5)», «t(6)», t(7)]; r = t(r) + «t(8)»;")]
    [TestCase("r = t(1) ? «t(2)» : t(3); r = [r, t(0) ? t(4) : «t(5)»];")]
    [TestCase("r = t(1) ? t(2) + «t(3)» : «t(4)»;")]
    [TestCase("r = t(1) && «t(2)»; r = [r, t(0) || «t(3)», t(null) ?? «t(4)»];")]
    [TestCase("r = t(1) && «t(2)»;")]
    [TestCase("r = o('a', { m(x, y) { return x + y; } })?.m(t(1), «t(2)»);")]
    [TestCase("r = [t(null)?.m(«t(1)»), o('a', { m(x) { return x; } })?.[key('k', 'm')](«t(2)»)];")]
    [TestCase("let x = 1; x += t(1) + «t(2)»; x += «t(3)»; r = x;")]
    [TestCase("const q = { p: 1 }; o('a', q).p += «t(2)»; o('b', q)[key('k', 'p')] += «t(3)»; o('c', q)[key('l', 'z')] = «t(4)»; r = q;")]
    [TestCase("const q = {}; o('a', q)[t('p')] = o('b', q)[t('q')] = «t(4)»; r = q;")]
    [TestCase("class C { [t('a')]() {} [«t('b')»]() {} static [t('c')] = t(1); } r = names(C);")]
    [TestCase("const C = class { static [t('a')]() {} static [«t('b')»]() {} static [t('c')]() {} }; r = names(C);")]
    [TestCase("const a = [t(1), «t(2)»], b = t(3), { c = t(4), ...d } = o('d', { e: 5 }); r = [a, b, c, d];")]
    [TestCase("const { a = t(1), b = «t(2)», c = t(3) } = o('d', {}); r = [a, b, c];")]
    [TestCase("if (t(1)) r = t(2) + «t(3)»; else r = «t(4)»; a: r = [r, «t(5)»]; { r = [r, «t(6)»]; } { say('x'); r = [r, «t(7)»]; }")]
    [TestCase("for (let i = t(0) + «t(1)», n = t(3); i < n; i++) r = [r, t(i), «t(i)»];")]
    [TestCase("for (var i = (t(0), «t(1)»), n = t(3); i < n; i++) { say('b'); r = [r, «t(i)»]; }")]
    [TestCase("for (const k in (t(0), «o('s', { x: 1, y: 2 })»)) r = [r, k, «t(1)»]; for (const k of [t(1), «t(2)»]) r = [r, k, t(3)];")]
    [TestCase("let i = 0; do r = [r, t(i), «t('b')»]; while (++i < «t(2)»); while (i-- > «t(0)») r = [r, t('w'), «t('x')»];")]
    [TestCase("switch (t(1)) { case «t(1)»: r = [t('a'), «t('b')»]; case 5: r = [r, t('c'), «t('d')»]; break; default: r = «t('e')»; }")]
    [TestCase("try { r = t(1) + «t(2)»; throw t('e') + «t('g')»; } catch (e) { r = [r, e, t('c'), «t('d')»]; } finally { r = [r, t('f'), «t('h')»]; say('end'); }")]
    [TestCase("for (const a of «list('s', [1, 2])») { try { r = [r, t(a), «t('b')»]; if (a === 1) continue; return [r, t('z'), «t('r')»]; } finally { r = [r, t('f'), «t('g')»]; } }")]
    [TestCase("with (o('a', { p: 1 })) r = [t(p), «t(2)», p];")]
    [TestCase("{ using a = (t(0), «res('a')»); r = [t(1), «t(2)»]; } { await using b = (t(0), «res('b')»); r = [r, t(3), «t(4)»]; }")]
    [TestCase("return [t(1), «t(2)», t(3)];")]
    [TestCase("throw t('e') + «t('f')» + t('g');")]

    // Kinds of operands that no row above has
    [TestCase("super[«key('k', 'p')»]++; r = super.p; «t(this, 'this')».#x++; --«t(this, 'this')».#x; r = [r, this.#x++, this.#x];")]
    [TestCase("super[«key('k', 'p')»] ??= «t(2)»; super.p &&= «t(3)»; «t(this, 'this')».#x ||= «t(4)»; «t(this, 'this')».#x **= «num('n', 2)»; r = this.#x;")]
    [TestCase("let x = 1; const f = () => x; x += «t(2)»; x ||= «t(3)»; x &&= t(4) + «t(5)»; r = f();")]
    [TestCase("r = «o('a', { tag(...x) { return x.length; } })»[«key('k', 'tag')»]`x${«t(1)»}y${t(2)}`;")]
    [TestCase("r = super[«key('k', 'm')»]`x${«t(1)»}y${«t(2)»}`;")]
    [TestCase("r = `a${t(1)}b${`c${t(2)}d${«t(3)»}`}e${«t(4)»}`;")]
    [TestCase("r = new («o('a', { K: Object })»[«key('k', 'K')»])(«t(null)») instanceof Object;")]
    [TestCase("r = [«o('a', { b: { m(x) { return x; } } })»?.[«key('k', 'b')»]?.m?.(«t(1)», ...«list('s', [2])»), «o('b', {})».n?.[«t('z')»](«t(2)»)];")]
    [TestCase("r = [delete o('a', { p: 1 })[«key('k', 'p')»], typeof o('b', { q: 1 })[«t('q')»], void o('c', { s: 1 })[«t('s')»]];")]
    [TestCase("r = [t(0), ...«list('a', [1, 2])», t(3), ...list('b', [4]), «t(5)», ...«t([6], 'c')»];")]
    [TestCase("const a = { get x() { say('get x'); return 1; }, [«key('k', 'y')»]: t(2), set x(v) { say('set x'); }, ...«o('s', { z: 3 })», ['q' + «t(4)»]: t(5) }; r = [a, a.x];")]
    [TestCase("class G extends t(Object, 'B') { #p = 1; [t('a')] = t(1); static accessor [«key('k', 'b')»] = t(2); static #q = t(3); [«t('c')»]() {} } r = names(G);")]
    [TestCase("r = typeof import(t('nothing'), { with: «o('w', {})» }).then(null, () => 0);")]
    [TestCase("r = [t(0), await [t(1), «t(2)»].length, «t(3)»];")]
    [TestCase("for (const { a = «t(1)», [«key('k', 'b')»]: b } = «o('s', { b: 2 })»; a < b;) { r = [a, «t(b)»]; break; }")]
    [TestCase("for (let [i = «t(0)», n = t(2)] = «list('s', [])»; i < n; i++) r = [r, «t(i)»];")]
    [TestCase("for (const [c, d = «t(1)»] in «o('s', { xy: 1, z: 2 })») r = [r, c, d, «t('b')»];")]

    // try and using
    [TestCase("try { r = «t(1)»; throw «t('e')»; } catch (e) { r = e + «t('c')»; } finally { r += «t('f')»; }")]
    [TestCase("try { return «t(1)»; } finally { «t('f')»; say('end'); }")]
    [TestCase("try { null.x; } catch ({ name = «t(1)», [«key('k', 'nothing')»]: m = «t(2)» }) { r = [name, m, «t(3)»]; }")]
    [TestCase("for (const a of «list('s', [1, 2])») { try { «t('b')»; } finally { «t('f')»; break; } }")]
    [TestCase("for (const a of [1, 2]) { try { if («t(a === 1)») continue; r = «t(a)»; } finally { «t('f')»; } }")]
    [TestCase("for (const a of «list('s', [1, 2])») { try { throw «t(a)»; } catch (e) { if («t(e === 1)») continue; return e; } finally { «t('f')»; } }")]
    [TestCase("{ using a = «res('a')», b = «res('b')»; r = «t(1)»; }")]
    [TestCase("for (using a of [«res('a')», «res('b')»]) { «t(1)»; }")]
    [TestCase("for (using a = «res('a')»; «t(!r)»; r = «t(1)») { «t(2)»; }")]
    [TestCase("for (await using a of [«res('a')», «res('b')»]) { «t(1)»; }")]
    [TestCase("{ await using a = «res('a')», b = «res('b')»; r = «t(1)»; }")]

    // Work that cannot suspend, in a frame that can, before, between and after operands that do
    [TestCase("const a = [5, 6, 7, 8]; let s = 0; for (let i = 0; i < a.length; i++) { s = s + a[i] * 2 - (a[i] + i) % 3; if (a[i] % 2 === 1 && s > i * 2) s += a[i] & 3; } r = «t(s)» + s * a[1] - «t((a[1] = 1, 2))» + s * a[1];")]
    [TestCase("let x = 2, y = 3; const a = [4, 5]; r = [(x + y) * (x - y), a[x - 1] * y - x, «t((x = 1, a[0] = 7))», (x + y) * (x - y), a[x - 1] * y - x, (x * y) % 2 === «t((y = 5, 1))», a[0] / (x + y), (x | y) ^ a[1]];")]
    [TestCase("let x = 1; for (let i = 0; i < 4; i++) { r = x + i + 2 + x; «t((x = i % 2 ? 1 : 'a', i))»; r = r + x + i; }")]
    [TestCase("let x = 1, s = 'q'; for (let i = 0; i < 3; i++) { x = x + i + 1 + 2; s = s + i + x + 'z'; } r = x + «t(1)» + x + 2 + s + «t((s = 'k', 2))» + s + 1;")]
    [TestCase("let x = 3, y = 0, n = null; r = [-(x * 2) + +y, !(x > y), «t((x = 1, 1))», !(x > 2) && !y, (n ?? x * 2) + 1, x > y ? -x : ~y, «t((y = 5, n = 4, 2))», (n ?? x) * 2, !(y < x) || y, (x++, y--, x + y)];")]
    [TestCase("let x = 3; r = [!«t(0)» && x > 2, -(«num('a', 2)» + x * 2), (x > 2 || «t(9)») && x * 3, (x++, «t(x)», x++, x * 2), x > 4 ? «t(x + 1)» - x * 2 : 'no', x];")]
    [TestCase("let x = 1, n = null; r = [(n ?? «t((x = 2, null))») ?? x * 3, (x > 1 && «t((x = 5, 0))») || x + 1, (x === 5 ? x * 2 : «t(1)») + x, !(x > 4 && «t(0)»)];")]
    [TestCase("let x = 1, s = 2; const q = { p: 1 }; x += q.p + x * 2; s += «t((x = 9, 1))»; q.p += s * x; x -= «t(s)»; q.p -= x + q.p; r = [x, s, q];")]
    [TestCase("const a = [1, 2, 3], q = { p: 1, n: 0 }; let s = 1; for (let i = 0; i < 3; i++) { a[i] += s * i; q.p -= a[i]; s *= a[i] + 1; s -= q.p % 5; q.n |= a[i] << 1; } r = [«t(s)», a, q, s];")]
    [TestCase("const a = [1, 2, 3]; let i = 0; a[i++] += «t(2)»; a[i] *= i + a[0]; a[i++] -= a[0] - «t(1)»; a[i]++; r = [a, i--, «t(i)», ++i];")]
    [TestCase("const q = { a: 0 }, a = [0, 0]; for (let i = 0; i < 2; i++) { q.a = i * 2 + q.a; a[i] = q.a + i; q['k' + i] = a[i]; } q.a = «t(5)»; a[0] = q.a * 2 + «t((q.a = 7, 1))»; a[q.a - 6] = q.a; r = [q, a];")]
    [TestCase("let s = 'a', u; for (let i = 0; i < 3; i++) { s += 'b' + i; u = s; s += i + 'c'; } «t((s += 'x', 1))»; s += s; const w = s; s += «t(s)»; s += 'y'; r = [s, u, w];")]
    [TestCase("let s = 'a'; const f = () => s; for (let i = 0; i < 3; i++) { s += i; if (i === 1) s += «t(f())»; s += 'z'; } r = [s, f()];")]
    [TestCase("for (let i = 0; i < 3; i++) { var v = i * 2, w = v + 1; let z = w; const c = z * v; r = (r ?? 0) + c; } var v = v + «t(1)», w = v * 2; r = [r, v, w];")]
    [TestCase("const a = [3, 1, 2]; let s = 0; for (let i = 0; i < 3; i++) { s += Math.max(a[i], i * 2) + Math.floor(s / 2); s += 'abc'.charCodeAt(i) % 7; } r = «t(s)» + Math.abs(-s) + Math.min(s, «t(4)»);")]
    [TestCase("let s = 2; const g = (x, y) => x * y + s; for (let i = 0; i < 3; i++) s = g(s, i) - i; r = g(s, 2) + g(«t(1)», s) + g(3, (s = «t(4)», s)) + g(s, s);")]
    [TestCase("class P { constructor(x, y) { this.x = x; this.y = y; } } let s = 0; for (let i = 0; i < 3; i++) { const p = new P(i, i * 2); s += p.x + p.y; } r = [new P(s, «t(1)»), new P(s, s + 1), «t(new P(s, 3).y)»];")]
    [TestCase("for (let i = 0; i < 3; i++) { const q = { a: i, b: { c: i * 2 }, get d() { return i; } }; r = (r ?? 0) + q.a + q.b.c + q.d; r += «t(q.b.c)»; }")]
    [TestCase("for (let i = 0; i < 2; i++) { eval('r = (r ?? 0) + i * 2; var e = i;'); «t(i)»; }")]
    [TestCase("const f = []; for (let i = 0; i < 2; i++) { for (let j = 0; j < 3; j++) { if (j === 1) continue; let k = i * 3 + j; f.push(() => [i, j, k]); } «t(i)»; } r = f.map(g => g());")]
    [TestCase("for (let i = 0; i < 2; i++) { let s = 0; for (let j = 0, n = 4; j < n; j++) { const k = i + j; if (k === 3) break; s += k; } r = (r ?? 0) + s + «t(s)»; }")]
    [TestCase("outer: for (let i = 0; i < 3; i++) { for (let j = 0; j < 3; j++) { if (j === 1 && i === 0) continue outer; if (i === 2) break outer; r = (r ?? '') + i + j; } «t(i)»; }")]
    [TestCase("for (let i = 0; i < 3; i++) { { let k = i; { const m = k * 2; r = (r ?? 0) + m; } } «t(i)»; { let k = r; r = k + 1; } }")]
    [TestCase("let i = 0; while (i < 4) { let j = 0; while (j < 4) { j++; if (j === 2) continue; if (j === 4) break; i += j; } do { i--; } while (i > 5); r = (r ?? 0) + «t(i)»; }")]
    [TestCase("let i = 0; while (i < 5) i++; do i++; while (i < «t(8)»); while (i < 12) { i = i + 1; } r = «t(i)» + i;")]
    [TestCase("for (let i = «t(0)»; i < 3; i++) { const f = () => i; r = (r ?? 0) + f() * 2; } for (let i = 0; i < 3; i++) r += i; r = [r, «t(1)»];")]
    [TestCase("const f = []; for (let i = 0; i < «t(2)»; i++) { f.push(() => i); r = (r ?? 0) + i; } r = [r, f.map(g => g())];")]
    [TestCase("const f = []; for (let i = 0; i < 2; i += «t(1)») { let k = i; f.push(() => [i, k]); } r = f.map(g => g());")]
    [TestCase("for (const k in «o('s', { a: 1, b: 2 })») { for (const m in { x: 1, b: 2, y: 3 }) { if (m === k) break; r = (r ?? '') + k + m; } «t('z')»; }")]
    [TestCase("for (const k in «o('s', { a: 1, b: 2 })») { const j = k + k; r = (r ?? '') + j; } for (var k in { c: 1, d: 2 }) r += k; r += «t(k)»;")]
    [TestCase("const f = []; for (const a of «list('s', [1, 2])») { for (const b of [a, a * 2, 9]) { if (b === 9) break; f.push(() => a + b); } «t('x')»; } r = f.map(g => g());")]
    [TestCase("for (let i = 0; i < 2; i++) { for (const [c, d = i] of list('n', [[3], [4, 5], [6]])) { if (c === 6) break; r = (r ?? 0) + c * d; } «t(i)»; for (const { p } of [{ p: 1 }, { p: 2 }]) r += p; }")]
    [TestCase("for (const a of «list('s', [1, 2, 3])») { const b = a * 2; r = (r ?? 0) + b; if (a === 2) break; } r += «t(1)»;")]
    [TestCase("const f = []; for (let a of «list('s', [1, 2, 3])») { a = a * 2; if (a === 4) continue; f.push(() => a); } r = f.map(g => g());")]
    [TestCase("const q = {}; let a; for (q.a of «list('s', [1, 2])») r = (r ?? 0) + q.a * 2; for (a of new Set([3, 4])) r += a; for ([a, q.b] of new Map([[5, 6]])) r += a * q.b; r = [r, q, «t(a)»];")]
    [TestCase("for (const a of «list('s', [1, 2])») { for (const b of list('n', [3, 4])) { if (a === 2) return r + b; r = (r ?? 0) + a * b; } «t(r)»; }")]
    [TestCase("for (const a of «list('s', [1, 2])») { for (const b of list('n', [3, 4])) { r = (r ?? 0) + b; if (a === 2 && b === 4) throw 'end ' + r; } }")]
    [TestCase("for (let i = 0; i < 3; i++) { try { if (i === 1) throw i; r = (r ?? '') + i; } catch (e) { const f = () => e * 2; r = (r ?? '') + 'c' + f(); } finally { r += 'f'; } «t(i)»; }")]
    [TestCase("const f = []; for (let i = 0; i < 2; i++) { try { throw «t(i)»; } catch (e) { f.push(() => e); r = (r ?? 0) + e; } try { null.x; } catch ({ name }) { r += name; } } r = [r, f.map(g => g())];")]
    [TestCase("for (let i = 0; i < 2; i++) { try { throw i; } catch (e) { r = (r ?? 0) + e; } finally { «t('f')»; } try { throw 5; } catch (e) { r += e + i; } }")]
    [TestCase("for (let i = 0; i < 3; i++) { try { throw i; } catch (e) { if («t(i === 1)») continue; r = (r ?? 0) + e; } }")]
    // Functions whose body is one return statement
    [TestCase("function f(a, b) { return a + b; } r = f(«t(1)», «t(2)») + f(«t(3)», 4);")]
    [TestCase("function inner() { return t(1); } function outer() { return inner() + t(2); } r = [outer(), «t(3)», outer()];")]
    [TestCase("r = [1, 2].map(function (x) { return x + 1; }).concat(«t(3)»).map(function () { return 0; });")]
    public void AnOperandThatSuspendsKeepsWhatIsAlreadyEvaluated(string body)
    {
        AssertNoDifferences(new Engine(), body);
    }

    /// <summary>
    /// A generator that the loop, the spread or the pattern resumes itself, without a call of its <c>next</c>, runs inside
    /// every kind of frame that suspends. A statement limit makes the loops take other lanes.
    /// </summary>
    [TestCase("for (const a of (function* () { t('g'); yield 1; t('h'); yield 2; t('i'); })()) { r = (r ?? 0) + a * «t(a)»; }")]
    [TestCase("const g = function* () { try { yield 1; yield 2; } finally { t('f'); } }; for (const a of g()) { if («t(a === 2)») break; r = a; } r = [r, «t(3)»];")]
    [TestCase("const g = function* () { try { yield 1; yield 2; } catch (e) { t('never'); } finally { t('f'); } }; for (const a of g()) { for (const b of g()) { if («t(b)» === 2) return [a, b, r]; r = (r ?? 0) + b; } }")]
    [TestCase("const g = function* () { const x = yield* list('s', [1, 2]); t(x); yield 3; }; for (const a of g()) r = [r, a, «t(a)»];")]
    [TestCase("const g = function* (n) { if (n) { yield n; yield* g(n - 1); } }; for (const a of g(3)) { const f = () => a; r = [r, f(), «t(a)»]; }")]
    [TestCase("const g = function* () { yield 1; throw t('bad'); }; try { for (const a of g()) r = «t(a)»; } catch (e) { r = [r, e, «t('c')»]; }")]
    [TestCase("const g = function* () { yield [1]; yield [2, 3]; }; for (const [a, b = «t(9)»] of g()) r = [r, a, b, ...g(), «t(a)»];")]
    [TestCase("const g = function* () { try { yield t(1); yield t(2); yield t(3); } finally { t('f'); } }; const [a, , b = «t(9)»] = g(); r = [a, b, «t(4)», ...g()];")]
    public void AGeneratorThatIsSteppedInAFrameThatSuspendsRunsOnce(string body)
    {
        AssertNoDifferences(new Engine(), body);
        AssertNoDifferences(new Engine(options => options.LimitStatements(10_000_000)), body);
    }

    private static void AssertNoDifferences(Engine engine, string body)
    {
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
    [TestCase("let i = 0; while («t(i < 2)») { t('b'); a = a + 5; i++; }")]
    [TestCase("let i = 0; while («t(true)») if (i++ > 2) break; a = i;")]
    [TestCase("while («t(false)») { t('b'); a = a + 5; }")]
    [TestCase("let i = 0; do { t('b'); a = a + 5; } while («t(++i < 3)»);")]
    [TestCase("for (let i = 0; «t(i < 2)»; i++) { t('b'); a = a + 5; }")]
    [TestCase("if («t(true)») { t('yes'); a = a + 5; } else a = a + 7; if («t(false)») a = a + 5; else { t('no'); a = a + 7; }")]
    [TestCase("switch («t(1)») { case t(2): a = 9; }")]
    [TestCase("switch («t(5)») { case t(2): a = 9; break; case (a = a + 5): t('five'); }")]
    [TestCase("switch («t(false)») { case a++ > 0: t('first'); case t(true): t('second'); break; default: a = a + 5; }")]
    [TestCase("for (const k in «t({ x: 1 })») { t(k); a = a + 5; } for (const k of «t([1])») { t(k); a = a + 5; }")]
    [TestCase("class C extends «t(Object)» { static [(a = a + 5, t('x'))]() {} static { t('block'); } }")]
    [TestCase("try { throw «t('e')»; } catch (e) { t('caught'); a = a + 5; }")]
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

    [TestCase("export const c = [t(1), «t(2)»], d = t(3); a = a + t(4) + «t(5)»; export default [t(6), «t(7)», a];")]
    [TestCase("export default «t(1)»; t('b'); a = a + 5;")]
    [TestCase("export default (a = a + «t(5)»); t(a);")]
    [TestCase("export default class extends «t(Object)» { static [(a = a + 5, t('x'))]() {} }; t('b');")]
    public void AnExportedDefaultThatSuspendsKeepsWhatIsAlreadyEvaluated(string body)
    {
        CompareModules(body);
    }

    /// <summary>
    /// A <c>yield</c> of an async generator suspends in stages: for the await of its operand, for the consumer, and for
    /// the await of what <c>return()</c> hands it. No operand of its statement may run again,
    /// whatever stage ends it. The logs are Node 26's.
    /// </summary>
    [TestCase("Promise.resolve('p')", false, "next", "'v'", "statement, before, -> p false, after, r beforevafter, h, -> last false, end hn2, -> undefined true, -> undefined true")]
    [TestCase("Promise.resolve('p')", false, "return", "'v'", "statement, before, -> p false, -> v true, -> undefined true, -> undefined true")]
    [TestCase("Promise.resolve('p')", false, "return", "Promise.reject('bad')", "statement, before, -> p false, -> threw bad, -> undefined true, -> undefined true")]
    [TestCase("Promise.resolve('p')", false, "throw", "'v'", "statement, before, -> p false, -> threw v, -> undefined true, -> undefined true")]
    [TestCase("Promise.resolve('p')", true, "next", "'v'", "statement, before, -> p false, after, r beforevafter, finally, f, g, fg, h, -> last false, end hn2, -> undefined true, -> undefined true")]
    [TestCase("Promise.resolve('p')", true, "return", "'v'", "statement, before, -> p false, finally, f, g, fg, -> v true, -> undefined true, -> undefined true")]
    [TestCase("Promise.resolve('p')", true, "return", "Promise.reject('bad')", "statement, before, -> p false, caught bad, c, d, cd, finally, f, g, fg, h, -> last false, end hn2, -> undefined true, -> undefined true")]
    [TestCase("Promise.resolve('p')", true, "throw", "'v'", "statement, before, -> p false, caught v, c, d, cd, finally, f, g, fg, h, -> last false, end hn2, -> undefined true, -> undefined true")]
    [TestCase("Promise.reject('no')", false, "next", "'v'", "statement, before, -> threw no, -> undefined true, -> undefined true, -> undefined true")]
    [TestCase("Promise.reject('no')", false, "return", "'v'", "statement, before, -> threw no, -> v true, -> undefined true, -> undefined true")]
    [TestCase("Promise.reject('no')", false, "return", "Promise.reject('bad')", "statement, before, -> threw no, -> threw bad, -> undefined true, -> undefined true")]
    [TestCase("Promise.reject('no')", false, "throw", "'v'", "statement, before, -> threw no, -> threw v, -> undefined true, -> undefined true")]
    [TestCase("Promise.reject('no')", true, "next", "'v'", "statement, before, caught no, c, d, cd, finally, f, g, fg, h, -> last false, end hv, -> undefined true, -> undefined true, -> undefined true")]
    [TestCase("Promise.reject('no')", true, "return", "'v'", "statement, before, caught no, c, d, cd, finally, f, g, fg, h, -> last false, -> v true, -> undefined true, -> undefined true")]
    [TestCase("Promise.reject('no')", true, "return", "Promise.reject('bad')", "statement, before, caught no, c, d, cd, finally, f, g, fg, h, -> last false, -> threw bad, -> undefined true, -> undefined true")]
    [TestCase("Promise.reject('no')", true, "throw", "'v'", "statement, before, caught no, c, d, cd, finally, f, g, fg, h, -> last false, -> threw v, -> undefined true, -> undefined true")]
    public void AYieldOfAnAsyncGeneratorRunsItsStatementOnce(string operand, bool inTry, string how, string argument, string expected)
    {
        var statement = $"log.push('statement'); r = t('before') + (yield {operand}) + t('after'); log.push('r ' + r);";
        var body = inTry
            ? $"try {{ {statement} }} catch (e) {{ log.push('caught ' + e); r = t('c') + await t('d'); log.push(r); }} finally {{ log.push('finally'); r = t('f') + await t('g'); log.push(r); }}"
            : statement;

        var log = new Engine().Evaluate($$"""
            (async () => {
              const log = [], t = x => { log.push(x); return x; };
              const g = async function* () { let r; {{body}} r = t('h') + (yield 'last'); log.push('end ' + r); };
              for (let pass = 0; pass < 2; pass++) {
                const it = g();
                for (const step of [() => it.next(), () => it.{{how}}({{argument}}), () => it.next('n2'), () => it.next('n3')])
                  try { const s = await step(); log.push('-> ' + s.value + ' ' + s.done); } catch (e) { log.push('-> threw ' + e); }
                log.push('|');
              }
              return log.join(', ');
            })()
            """).UnwrapIfPromise(TestBudgets.WedgeCeiling).AsString();

        log.Should().Be($"{expected}, |, {expected}, |");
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
        // the result of the yield is seen, also when it only converts it.
        class Held {
          constructor(value, say) { this.value = value; this.say = say; }
          [Symbol.toPrimitive]() { this.say('converted what was handed out'); return NaN; }
        }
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
            hold: value => new Held(value, say),
            one: function* (value) { return yield new Held(value, say); },
            oneAsync: async function* (value) { return yield new Held(value, say); },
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
          // Both kinds in one statement, beside each other and one in the other. Only for all operands at once.
          const mixed = [
            { name: 'async generator, await and yield', suspend: (x, i) => i % 2 ? yielded(x) : awaited(x) },
            { name: 'async generator, yield and await', suspend: (x, i) => i % 2 ? awaited(x) : yielded(x) },
            { name: 'async generator, nested', suspend: (x, i) => i % 2 ? yielded(awaited(x)) : awaited(yielded(x)) },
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
          for (const frame of mixed) await compare('all operands', { driver: 'asyncGenerator', prefix: 'async *', ...frame }, completes, frame.suspend);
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
