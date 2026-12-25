// The playground: one editor, and the code it holds runs in Jint (in a worker, compiled to WebAssembly) and in the
// browser's own engine (in a sandboxed worker). Each engine's output is in its own tab, and Compare lines them up.
// The code, the options and the selected tab are kept in the URL fragment, so a link opens the same playground.
// The markup is in _includes/playground.html.
import { JintHost } from "./jint-host.js";
import { BrowserHost, browserEngine } from "./browser-host.js";
import { DEFAULT_SAMPLE, SAMPLES } from "./samples.js";
import { CULTURES, LIMITS, TIME_ZONES, WEB_APIS, changedOptions, decodeState, defaultOptions, encodeState, normalizeOptions, toCSharp } from "./state.js";
import { createEditor } from "./editor.js";
import { compareOutputs, outputLines } from "./compare.js";

const HASH_DELAY_MS = 400;
const ENGINES = ["jint", "browser"];

const $ = id => document.getElementById("pg-" + id);
const root = document.querySelector(".pg");
const form = $("options").querySelector("form");
const engine = browserEngine();
const labels = { jint: "Jint", browser: engine.engine, compare: "Compare" };
const relative = path => new URL(path, import.meta.url).href;

let options = defaultOptions();
let tab = "jint";
let jintInfo = null;
let jintFailed = false;
let hashTimer;
const targets = { jint: true, browser: true };
const emptyRun = () => ({ status: "idle", lines: [], result: null });
const runs = { jint: emptyRun(), browser: emptyRun() };

/** An element: h("p", { className: "x" }, "text", child). Text is never read as HTML. */
function h(name, properties, ...children) {
  const element = Object.assign(document.createElement(name), properties);
  element.append(...children);
  return element;
}

// The state and the link

function load(state, { undoable = false } = {}) {
  editor.setCode(state.code, { undoable });
  options = normalizeOptions(state.options);
  tab = state.tab;
  showSample(state.code);
  showOptions();
  showTabs();
  clearTimeout(hashTimer);
}

function showSample(code) {
  const changed = JSON.stringify(changedOptions(options));
  $("sample").value = SAMPLES.find(s => s.code === code && JSON.stringify(s.options ?? {}) === changed)?.id ?? "";
}

function scheduleHash() {
  clearTimeout(hashTimer);
  hashTimer = setTimeout(writeHash, HASH_DELAY_MS);
}

async function writeHash() {
  clearTimeout(hashTimer);
  const hash = await encodeState({ code: editor.getCode(), options, tab });
  history.replaceState(history.state, "", "#" + hash);
}

async function copy(button, text, copied, failed) {
  const label = button.textContent;
  button.disabled = true;
  try {
    await navigator.clipboard.writeText(text());
    button.textContent = copied;
  } catch {
    button.textContent = failed;
  }
  $("announce").textContent = button.textContent;
  setTimeout(() => {
    button.textContent = label;
    button.disabled = false;
  }, 1800);
}

// Options

function showOptions() {
  for (const input of form.elements) {
    const value = options[input.name];
    if (input.type === "radio") input.checked = Boolean(input.value) === value;
    else if (input.name === "webApis") input.checked = options.webApis.includes(input.value);
    else if (input.type === "checkbox" && input.name) input.checked = value;
    else if (input.name) input.value = value;
  }
  const count = Object.keys(changedOptions(options)).length;
  $("count").hidden = count === 0;
  $("count").textContent = count;
  $("reset").disabled = count === 0;
  $("csharp").textContent = toCSharp(options);
  $("file").textContent = options.module ? "main.mjs" : "script.js";
  $("hint").textContent = `${options.module ? "Module" : "Script"}${options.strict ? ", strict" : ""} · Ctrl+Enter to run · Esc, then Tab to leave`;
}

function setOptions(changes) {
  options = normalizeOptions({ ...options, ...changes });
  showOptions();
  scheduleHash();
}

function toggleOptions(open) {
  $("options").hidden = !open;
  $("options-button").ariaExpanded = String(open);
}

// Output

const ms = value => value < 10 ? value.toFixed(2) + " ms" : Math.round(value).toLocaleString("en-US") + " ms";

function statusText({ status, result }) {
  switch (status) {
    case "ok": return typeof result.durationMs === "number" ? ms(result.durationMs) : "";
    case "timeout": return "time limit";
    default: return status;
  }
}

// The output tabs follow the engine chips: a tab per selected engine, and Compare only when both are selected.
// Removing the selected one selects the first tab left.
function visibleTabs() {
  const names = ENGINES.filter(name => targets[name]);
  return names.length === 2 ? [...names, "compare"] : names;
}

function showTabs() {
  const visible = visibleTabs();
  if (visible.length > 0 && !visible.includes(tab)) {
    tab = visible[0];
  }
  for (const name of Object.keys(labels)) {
    const button = $("tab-" + name);
    const selected = tab === name && visible.length > 0;
    button.hidden = !visible.includes(name);
    button.ariaSelected = String(selected);
    button.tabIndex = selected ? 0 : -1;
    $("panel-" + name).hidden = !selected;
  }
  $("no-engine").hidden = visible.length > 0;
  $("run").disabled = visible.length === 0;
}

function selectTab(name) {
  if (tab !== name) {
    tab = name;
    showTabs();
    scheduleHash();
  }
}

function showStatus(name, kind, text) {
  const status = $("tab-" + name).querySelector(".pg-status");
  status.className = "pg-status pg-status--" + kind;
  status.replaceChildren(...text ? [h("span", { className: "pg-dot" }), text] : []);
}

function appendLine(name, line) {
  runs[name].lines.push(line);
  const table = line.text.startsWith("\u250c") ? " pg-line--table" : "";
  const element = h("div", { className: `pg-line pg-line--${line.level}${table}` }, line.text);
  element.style.paddingInlineStart = line.depth * 1.25 + 0.75 + "rem";
  $("panel-" + name).firstElementChild.append(element);
}

const RESULT_LABELS = { ok: "Result", timeout: "Time limit", stopped: "Stopped", error: "Uncaught" };

function resultElement({ status, value, error, line, column }) {
  const label = h("span", { className: "pg-result-label" }, RESULT_LABELS[status]);
  if (line) {
    const place = `line ${line}${column ? `, column ${column}` : ""}`;
    label.append(h("button", { type: "button", className: "pg-link", onclick: () => editor.goToLine(line) }, place));
  }
  return h("div", { className: status === "ok" ? "pg-result" : "pg-result pg-result--error" }, label, h("div", { className: "pg-result-value" }, status === "ok" ? value : error));
}

/** Shows a run from its start: its status, its lines so far and its result. */
function showRun(name) {
  const run = runs[name];
  const panel = $("panel-" + name);
  const output = panel.firstElementChild;
  output.replaceChildren();
  if (run.status === "idle") {
    const loading = name === "jint" && !jintInfo && !jintFailed;
    output.append(h("p", { className: "pg-placeholder" }, loading ? "Loading Jint…" : `Press Run to see the output of ${labels[name]}.`));
  }
  const lines = run.lines;
  run.lines = [];
  lines.forEach(line => appendLine(name, line));
  showResult(name);
}

function showResult(name) {
  const { status, result } = runs[name];
  const panel = $("panel-" + name);
  if (result) {
    panel.firstElementChild.append(resultElement(result));
  }
  panel.querySelector(".pg-footer-end").textContent = typeof result?.durationMs === "number" ? "ran in " + ms(result.durationMs) : "";
  showStatus(name, status, status === "idle" ? "" : statusText(runs[name]));
  showComparison();
  const running = ENGINES.some(e => runs[e].status === "running");
  $("run").hidden = running;
  $("stop").hidden = !running;
}

function showComparison() {
  const comparison = compareOutputs(outputLines(runs.jint), outputLines(runs.browser));
  const output = $("panel-compare").firstElementChild;
  if (!comparison.ready) {
    showStatus("compare", "idle", "");
    output.replaceChildren(h("p", { className: "pg-placeholder" }, "Run the code in both engines to compare their output."));
    return;
  }
  const { same, differences, rows } = comparison;
  showStatus("compare", same ? "ok" : "error", same ? "same" : `${differences} difference${differences === 1 ? "" : "s"}`);
  const summary = h("p", { className: "pg-compare-summary" + (same ? " pg-compare-summary--same" : "") });
  if (same) {
    summary.append("Both engines printed the same output and result.");
  } else {
    summary.append(`The output differs on ${differences} line${differences === 1 ? "" : "s"}. Timings printed by `, h("code", {}, "console.time"), " are expected to differ.");
  }
  const cell = (text, diff) => h("td", { className: (diff ? "pg-diff" : "") + (text === null ? " pg-empty" : "") }, text ?? "");
  output.replaceChildren(summary, h("table", { className: "pg-compare" },
    h("thead", {}, h("tr", {}, ...ENGINES.map(name => h("th", { scope: "col" }, labels[name])))),
    h("tbody", {}, ...rows.map(row => h("tr", {}, cell(row.left, row.diff), cell(row.right, row.diff))))));
}

function showJintInfo() {
  const info = $("panel-jint").querySelector("[data-info]");
  if (jintFailed) {
    info.className = "pg-warning";
    info.textContent = "Jint could not start. Building locally? Publish the playground runtime first: see docs/README.md.";
    return;
  }
  const [version, sha] = jintInfo.version.split("+");
  info.replaceChildren("Jint " + version);
  if (sha) {
    info.append(" (", h("a", { href: "https://github.com/sebastienros/jint/commit/" + sha, target: "_blank", rel: "noreferrer" }, sha.slice(0, 7)), ")");
  }
  info.append(` · .NET on WebAssembly, in a worker · started in ${jintInfo.bootMs.toLocaleString("en-US")} ms`);
}

function showBrowserInfo() {
  const info = $("panel-browser").querySelector("[data-info]");
  const name = engine.engine === "Browser" ? "This browser's engine" : engine.engine;
  info.title = "The code runs in a Web Worker created in a sandboxed iframe: it cannot reach this site's storage or cookies. An opaque origin is not a secure context, so crypto.subtle and crypto.randomUUID are not available.";
  info.textContent = `${name}${engine.browser ? ` (${engine.browser})` : ""} · sandboxed worker${browserHost.origin ? `, origin ${browserHost.origin}` : ""}, not a secure context`;
}

// Runs

// Each run has a token: a run that a newer one replaced (and so stopped) must not write over the newer one.
let runToken = 0;

async function runIn(name, token, start) {
  runs[name] = { status: "running", lines: [], result: null };
  showRun(name);
  const result = await start(line => {
    if (token === runToken) appendLine(name, line);
  });
  if (token === runToken) {
    Object.assign(runs[name], { result, status: result.status });
    showResult(name);
  }
  return result;
}

async function run() {
  const token = ++runToken;
  const code = editor.getCode();
  const { module, webApis, ...rest } = normalizeOptions(options);
  const { strict, timeoutMs } = rest;
  editor.markError(null);
  $("announce").textContent = "";
  // An engine that does not run this time forgets its last output, which was for other code.
  for (const name of ENGINES.filter(name => !targets[name])) {
    runs[name] = emptyRun();
    showRun(name);
  }
  const formatter = await formatterSource;
  if (token !== runToken) {
    return;
  }
  const start = {
    jint: onConsole => jintHost.run({ code, module, formatter, options: { ...rest, webApis } }, timeoutMs, onConsole),
    browser: onConsole => browserHost.run({ code, module, strict, timeoutMs, formatter }, timeoutMs, onConsole)
  };
  const names = ENGINES.filter(name => targets[name]);
  const results = await Promise.all(names.map(name => runIn(name, token, start[name])));
  if (token === runToken) {
    $("announce").textContent = names.map(name => `${labels[name]}: ${statusText(runs[name])}`).join(". ");
    editor.markError(results[names.indexOf("jint")]?.line ?? null);
    showBrowserInfo();
  }
}

function stop() {
  jintHost.stop();
  browserHost.stop();
}

// The page

$("sample").append(...SAMPLES.map(sample => new Option(sample.name, sample.id)));
form.elements.culture.append(...CULTURES.map(culture => new Option(culture || "Browser's", culture)));
form.elements.timeZone.append(...TIME_ZONES.map(zone => new Option(zone || "Browser's", zone)));
$("web-apis").append(...WEB_APIS.map(api => h("label", { className: "pg-check", title: api.hint ?? "" },
  h("input", { type: "checkbox", name: "webApis", value: api.id }), " " + api.label)));
for (const [name, { min, max }] of Object.entries(LIMITS)) {
  Object.assign(form.elements[name], { min, max });
}
for (const element of document.querySelectorAll("[data-browser]")) {
  element.textContent = labels.browser;
}
document.querySelector("[data-target=browser]").parentElement.title = `Run in your browser's engine (${engine.browser || "this browser"})`;

const editor = createEditor($("editor"), {
  code: "",
  onChange: () => {
    $("sample").value = "";
    scheduleHash();
  },
  onRun: run
});

$("sample").addEventListener("change", ({ target }) => {
  const sample = SAMPLES.find(s => s.id === target.value);
  if (sample) {
    load({ code: sample.code, options: { ...defaultOptions(), ...sample.options }, tab }, { undoable: true });
    scheduleHash();
    run();
  }
});
$("run").addEventListener("click", run);
$("stop").addEventListener("click", stop);
$("share").addEventListener("click", async () => {
  await writeHash();
  copy($("share"), () => location.href, "Link copied", "Copy the address bar");
});
$("copy").addEventListener("click", () => copy($("copy"), () => toCSharp(options), "Copied", "Copy failed"));
$("options-button").addEventListener("click", () => toggleOptions($("options").hidden));
$("reset").addEventListener("click", () => setOptions(defaultOptions()));
for (const input of document.querySelectorAll("[data-target]")) {
  input.addEventListener("change", () => {
    targets[input.dataset.target] = input.checked;
    showTabs();
  });
}
for (const button of document.querySelectorAll("[data-apis]")) {
  const lists = { all: WEB_APIS.map(api => api.id), none: [], default: defaultOptions().webApis };
  button.addEventListener("click", () => setOptions({ webApis: lists[button.dataset.apis] }));
}
form.addEventListener("submit", event => event.preventDefault());
form.addEventListener("change", ({ target }) => {
  if (target.type === "radio") setOptions({ module: Boolean(target.value) });
  else if (target.name === "webApis") setOptions({ webApis: [...form.querySelectorAll("[name=webApis]:checked")].map(i => i.value) });
  else setOptions({ [target.name]: target.type === "checkbox" ? target.checked : target.value });
});
const tablist = document.querySelector(".pg-tabs");
tablist.addEventListener("click", event => {
  const name = event.target.closest("[data-tab]")?.dataset.tab;
  if (name) selectTab(name);
});
tablist.addEventListener("keydown", event => {
  const names = visibleTabs();
  const step = { ArrowRight: 1, ArrowLeft: -1 }[event.key];
  if (step) {
    selectTab(names.at((names.indexOf(tab) + step) % names.length));
    $("tab-" + tab).focus();
  }
});
// A link pasted into the address bar of an open playground. The page's own writes use replaceState, which raises no
// hashchange.
addEventListener("hashchange", async () => {
  const state = await decodeState(location.hash);
  if (state) {
    load(state);
    run();
  }
});

const [formatterSource, workerSource] = ["runtime/format.js", "runtime/browser-worker.js"].map(path => fetch(relative(path)).then(response => response.text()));
const jintHost = new JintHost(relative(`../../playground-runtime/worker.js?v=${root.dataset.build || "dev"}`));
jintHost.onStatus = status => {
  jintFailed = status === "failed";
  if (jintFailed) showJintInfo();
};
jintHost.start().then(info => {
  jintInfo = info;
  showJintInfo();
  if (runs.jint.status === "idle") showRun("jint");
}, () => {});
const browserHost = new BrowserHost(await workerSource);
showBrowserInfo();

const linked = await decodeState(location.hash);
load(linked ?? { code: DEFAULT_SAMPLE.code, options, tab });
toggleOptions(Object.keys(changedOptions(options)).length > 0 && matchMedia("(min-width: 1280px)").matches);
run();
