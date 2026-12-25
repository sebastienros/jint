// Tests of the playground's page logic (docs/_content/assets/playground/): the link state, the options it accepts,
// the Compare alignment, and the value formatter both engines evaluate. Run with `node --test docs/tests/*.test.mjs`.
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { test } from "node:test";
import vm from "node:vm";
import { changedOptions, decodeState, defaultOptions, encodeState, normalizeOptions, toCSharp } from "../_content/assets/playground/state.js";
import { compareOutputs, outputLines } from "../_content/assets/playground/compare.js";
import { Host } from "../_content/assets/playground/host.js";

const formatter = vm.runInNewContext(readFileSync(new URL("../_content/assets/playground/runtime/format.js", import.meta.url), "utf8"));
const inContext = code => vm.runInNewContext(code);

test("a state survives the link", async () => {
  const state = { code: "console.log('héllo ❤');\n".repeat(50), options: { ...defaultOptions(), strict: true, culture: "fr-FR", webApis: ["Timers", "Storage"] }, tab: "compare" };
  const hash = await encodeState(state);
  assert.match(hash, /^v1\.[A-Za-z0-9_-]+$/);
  const decoded = await decodeState("#" + hash);
  assert.equal(decoded.code, state.code);
  assert.equal(decoded.tab, "compare");
  assert.deepEqual(decoded.options, normalizeOptions(state.options));
});

test("a link stores only the options that changed", async () => {
  const hash = await encodeState({ code: "1", options: defaultOptions(), tab: "jint" });
  const plain = await decodeState(hash);
  assert.deepEqual(plain.options, defaultOptions());
  assert.equal(plain.tab, "jint");
  assert.deepEqual(changedOptions({ ...defaultOptions(), timeoutMs: 1000 }), { timeoutMs: 1000 });
});

test("anything that is not a link reads as nothing", async () => {
  for (const hash of [undefined, "", "#", "#v1.", "#v1.!!!", "#v2.abc", "#hello", "#v1.AAAA", "#v1." + Buffer.from("not deflate").toString("base64url")]) {
    assert.equal(await decodeState(hash), null, String(hash));
  }
});

test("options from a link are clamped and filtered", () => {
  const options = normalizeOptions({ timeoutMs: 1e12, maxStatements: -5, memoryMb: "64", strict: "yes", culture: "xx-EVIL", timeZone: "../../etc", webApis: ["Storage", "Workers", "Fetch", "Timers"], extra: 1 });
  assert.equal(options.timeoutMs, 60000);
  assert.equal(options.maxStatements, 0);
  assert.equal(options.memoryMb, 64);
  assert.equal(options.strict, false);
  assert.equal(options.culture, "");
  assert.equal(options.timeZone, "");
  assert.deepEqual(options.webApis, ["Timers", "Storage"]);
  assert.equal("extra" in options, false);
  assert.deepEqual(normalizeOptions(null), defaultOptions());
});

test("the C# names the options that changed", () => {
  const csharp = toCSharp({ ...defaultOptions(), module: true, maxStatements: 1000, culture: "de-DE" });
  assert.match(csharp, /options\.LimitStatements\(1000\);/);
  assert.match(csharp, /CultureInfo\.GetCultureInfo\("de-DE"\)/);
  assert.match(csharp, /using System\.Globalization;/);
  assert.match(csharp, /ImportAsync\("main"\)/);
  assert.doesNotMatch(toCSharp(defaultOptions()), /Strict|LimitStatements|Globalization/);
});

test("the C# keeps function source text, as the playground does", () => {
  assert.match(toCSharp(defaultOptions()), /options\.RetainFunctionSourceText = true;/);
});

test("compare aligns lines one engine did not print", () => {
  const run = (lines, value) => ({ status: "ok", lines: lines.map(text => ({ level: "log", depth: 0, text })), result: { status: "ok", value } });
  const same = compareOutputs(outputLines(run(["a", "b"], "1")), outputLines(run(["a", "b"], "1")));
  assert.equal(same.same, true);
  const diff = compareOutputs(outputLines(run(["a", "x", "b"], "1")), outputLines(run(["a", "b"], "2")));
  assert.equal(diff.same, false);
  assert.deepEqual(diff.rows.map(r => [r.left, r.right]), [["a", "a"], ["x", null], ["b", "b"], ["⇒ 1", "⇒ 2"]]);
  assert.equal(compareOutputs(null, []).ready, false);
});

test("the formatter prints values as util.inspect does", () => {
  const cases = [
    ["1", "1"],
    ["-0", "-0"],
    ["'a\\nb'", "'a\\nb'"],
    ["10n", "10n"],
    ["Symbol('s')", "Symbol(s)"],
    ["[1, 'two', [3, [4, [5]]]]", "[ 1, 'two', [ 3, [ 4, [Array] ] ] ]"],
    ["({ a: 1, 'b-c': { d: undefined }, [Symbol.iterator]: null })", "{ a: 1, 'b-c': { d: undefined }, [Symbol(Symbol.iterator)]: null }"],
    ["[1, , 3]", "[ 1, <1 empty item>, 3 ]"],
    ["new Map([['k', { v: 1 }]])", "Map(1) { 'k' => { v: 1 } }"],
    ["new Set([1, 2])", "Set(2) { 1, 2 }"],
    ["new Date(0)", "1970-01-01T00:00:00.000Z"],
    ["/a+/gi", "/a+/gi"],
    ["new TypeError('bad')", "TypeError: bad"],
    ["(class A {})", "[class A]"],
    ["(async function f() {})", "[AsyncFunction: f]"],
    ["(() => {})", "[Function (anonymous)]"],
    ["new (class Point { constructor() { this.x = 1; } })()", "Point { x: 1 }"],
    ["Object.create(null)", "[Object: null prototype] {}"],
    ["({ get g() { throw new Error('getter ran'); } })", "{ g: [Getter] }"],
    ["(() => { const o = { name: 'o' }; o.self = o; return o; })()", "{ name: 'o', self: [Circular] }"],
    ["new Uint8Array([1, 2])", "Uint8Array(2) [ 1, 2 ]"],
    ["Promise.resolve(1)", "Promise {}"],
    ["(() => { class E extends Error { get message() { return 'from a getter'; } } return new E(); })()", "Error: from a getter"],
    ["Array.from({ length: 26 }, (_, i) => i * 7)", "[\n    0,   7,  14,  21,  28,  35,  42,\n   49,  56,  63,  70,  77,  84,  91,\n   98, 105, 112, 119, 126, 133, 140,\n  147, 154, 161, 168, 175\n]"],
    ["new Uint8Array(200).length", "200"]
  ];
  for (const [code, expected] of cases) {
    assert.equal(formatter.inspect(inContext(code)), expected, code);
  }
});

test("the formatter formats console arguments", () => {
  assert.equal(formatter.formatArgs(["a", 1, "b"]), "a 1 b");
  assert.equal(formatter.formatArgs(["%s is %d years, %o", "Jint", 12.5, { a: 1 }]), "Jint is 12 years, { a: 1 }");
  assert.equal(formatter.formatArgs(["100%%", "x"]), "100% x");
  assert.equal(formatter.formatArgs(["%c styled", "color: red"]), " styled");
  assert.equal(formatter.formatError(inContext("new RangeError('r')")), "RangeError: r");
  assert.equal(formatter.formatError("plain"), "plain");
  assert.equal(formatter.formatTable(inContext("[{ a: 1 }, { a: 2, b: 'x' }]")), [
    "┌─────────┬───┬─────┐",
    "│ (index) │ a │ b   │",
    "├─────────┼───┼─────┤",
    "│ 0       │ 1 │     │",
    "│ 1       │ 2 │ 'x' │",
    "└─────────┴───┴─────┘"
  ].join("\n"));
});

/** An engine that starts when the test says so, and records what the host does with it. */
class FakeHost extends Host {
  backstopMs = 20;
  log = [];
  started = new Promise(resolve => { this.finishStart = resolve; });
  start() { return this.started; }
  post({ id, request }) { this.log.push(`post ${id} ${request}`); }
  kill() { this.log.push("kill"); }
}
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));

test("a run that starts while the engine loads takes the place of the earlier one", async () => {
  const host = new FakeHost();
  const first = host.run("first", 10, () => {});
  const second = host.run("second", 1000, () => {});
  assert.equal((await first).status, "stopped");
  host.finishStart();
  // Longer than the first run's limit: it must not end the second one.
  await wait(60);
  assert.deepEqual(host.log, ["post 2 second"]);
  host.receive({ id: 1, type: "done", result: { status: "ok", value: "late" } });
  host.receive({ id: 2, type: "done", result: { status: "ok", value: "2" } });
  assert.deepEqual(await second, { status: "ok", value: "2" });
});

test("a run that is stopped while the engine loads never runs", async () => {
  const host = new FakeHost();
  const run = host.run("code", 10, () => {});
  host.stop();
  host.finishStart();
  assert.equal((await run).status, "stopped");
  await wait(60);
  assert.deepEqual(host.log, []);
});

test("a run that does not end is ended after its limit, and stop ends one at once", async () => {
  const host = new FakeHost();
  host.finishStart();
  assert.equal((await host.run("endless", 10, () => {})).status, "timeout");
  const stopped = host.run("endless", 1000, () => {});
  await wait(0);
  host.stop();
  assert.equal((await stopped).status, "stopped");
  assert.deepEqual(host.log, ["post 1 endless", "kill", "post 2 endless", "kill"]);
});
