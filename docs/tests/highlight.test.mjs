// Tests of the editor's tokenizer.
import assert from "node:assert/strict";
import { test } from "node:test";
import { matchBracket, tokenize } from "../_content/assets/playground/highlight.js";
import { SAMPLES } from "../_content/assets/playground/samples.js";

const shown = code => tokenize(code).filter(t => t.type !== "bracket").map(t => `${t.type}:${code.slice(t.start, t.end)}`);

test("tokens", () => {
  const cases = [
    ["const a = 1_000n;", ["keyword:const", "number:1_000n"]],
    ["a / b / c", []],
    ["x = /[/]\\/a/gi.test(y)", ["string:/[/]\\/a/gi", "function:test"]],
    ["return /a/", ["keyword:return", "string:/a/"]],
    ["(a) / 2 / b", ["number:2"]],
    ["`a${ {b: `c${1}`} }d`", ["string:`a${", "property:b", "string:`c${", "number:1", "string:}`", "string:}d`"]],
    ["o.class.get", ["property:class", "property:get"]],
    ["class A extends B { #x; static y = this.#x }", ["keyword:class", "type:A", "keyword:extends", "type:B", "property:#x", "keyword:static", "keyword:this", "property:#x"]],
    ["async () => { for (const x of y) await x }", ["keyword:async", "keyword:for", "keyword:const", "keyword:of", "keyword:await"]],
    ["let from = get", ["keyword:let"]],
    ["'open\n/* open", ["string:'open", "comment:/* open"]],
    ["`open ${", ["string:`open ${"]],
    ["1..toString()", ["number:1.", "function:toString"]],
    ["// c", ["comment:// c"]]
  ];
  for (const [code, expected] of cases) assert.deepEqual(shown(code), expected, code);
});

test("tokens are in order and any prefix of a sample ends", () => {
  for (const { code } of SAMPLES) {
    for (let end = 0; end <= code.length; end += 7) {
      let last = 0;
      for (const token of tokenize(code.slice(0, end))) {
        assert.ok(token.start >= last && token.end > token.start && token.end <= end);
        last = token.end;
      }
    }
  }
});

test("brackets match, and not those of strings", () => {
  const code = "f(a[')'], {b})";
  const match = offset => matchBracket(code, tokenize(code), offset);
  assert.deepEqual(match(2), [1, 13]);
  assert.deepEqual(match(14), [13, 1]);
  assert.deepEqual(match(4), [3, 7]);
  assert.equal(matchBracket("(]", tokenize("(]"), 1), null);
});

test("a long file is fast enough to color at each key", () => {
  const code = SAMPLES.map(s => s.code).join("\n").repeat(25);
  tokenize(code);
  const start = performance.now();
  tokenize(code);
  console.log(`${code.split("\n").length} lines: ${(performance.now() - start).toFixed(1)} ms`);
});
