<script setup>
// The playground: one editor, and the code it holds runs in Jint (in a worker, compiled to WebAssembly) and in the
// browser's own engine (in a sandboxed worker). Each engine's output is in its own tab, and Compare lines them up.
// The code, the options and the selected tab are kept in the URL fragment, so a link opens the same playground.
import { computed, nextTick, onBeforeUnmount, onMounted, reactive, ref, shallowRef, watch } from "vue";
import { withBase } from "vitepress";
import formatterSource from "./runtime/format.js?raw";
import browserWorkerSource from "./runtime/browser-worker.js?raw";
import { JintHost } from "./jint-host.js";
import { BrowserHost, browserEngine } from "./browser-host.js";
import { DEFAULT_SAMPLE, SAMPLES } from "./samples.js";
import { CULTURES, LIMITS, TIME_ZONES, WEB_APIS, changedOptions, decodeState, defaultOptions, encodeState, normalizeOptions, toCSharp } from "./state.js";
import { createEditor } from "./editor.js";
import { compareOutputs, outputLines } from "./compare.js";

const HASH_DELAY_MS = 400;

const engine = browserEngine();
const browserLabel = engine.engine === "Browser" ? "Browser" : engine.engine;

const editorElement = ref(null);
const editor = shallowRef(null);
const code = ref("");
const options = reactive(defaultOptions());
const tab = ref("jint");
const sampleId = ref(DEFAULT_SAMPLE.id);
const showOptions = ref(false);
const showCSharp = ref(false);
const targets = reactive({ jint: true, browser: true });
const shareLabel = ref("Share");
const copyLabel = ref("Copy");
const jintInfo = ref(null);
const jintStatus = ref("loading");
const sandboxOrigin = ref("");

const emptyRun = () => ({ status: "idle", lines: [], result: null });
const runs = reactive({ jint: emptyRun(), browser: emptyRun() });
const running = computed(() => runs.jint.status === "running" || runs.browser.status === "running");
// The output tabs follow the engine chips: a tab per selected engine, and Compare only when both are selected.
const engines = computed(() => ["jint", "browser"].filter(name => targets[name]));
const tabs = computed(() => engines.value.length === 2 ? [...engines.value, "compare"] : engines.value);
const changedCount = computed(() => Object.keys(changedOptions(options)).length);
const csharp = computed(() => toCSharp(options));
const comparison = computed(() => compareOutputs(outputLines(runs.jint), outputLines(runs.browser)));
const jintVersion = computed(() => {
  const version = jintInfo.value?.version ?? "";
  const [name, sha] = version.split("+");
  return { name, sha: sha?.slice(0, 7) ?? "", fullSha: sha ?? "" };
});

let jintHost;
let browserHost;
let hashTimer;
let loading = false;

function setCode(value) {
  code.value = value;
  editor.value?.setCode(value);
}

function load(state) {
  loading = true;
  setCode(state.code);
  Object.assign(options, normalizeOptions(state.options));
  tab.value = state.tab ?? "jint";
  sampleId.value = SAMPLES.find(s => s.code === state.code && JSON.stringify(changedOptions(normalizeOptions(state.options))) === JSON.stringify(s.options ?? {}))?.id ?? "";
  nextTick(() => { loading = false; });
}

function loadSample(id) {
  const sample = SAMPLES.find(s => s.id === id);
  if (sample) {
    load({ code: sample.code, options: { ...defaultOptions(), ...sample.options }, tab: tab.value });
    sampleId.value = sample.id;
    scheduleHash();
    run();
  }
}

function scheduleHash() {
  clearTimeout(hashTimer);
  hashTimer = setTimeout(writeHash, HASH_DELAY_MS);
}

async function writeHash() {
  clearTimeout(hashTimer);
  const hash = await encodeState({ code: code.value, options, tab: tab.value });
  history.replaceState(history.state, "", "#" + hash);
}

watch(code, () => {
  if (!loading) {
    sampleId.value = "";
    scheduleHash();
  }
});
watch(options, () => {
  if (!loading) {
    scheduleHash();
  }
}, { deep: true });
// Unchecking the engine of the selected tab, or one of the two Compare needs, selects the first tab left.
watch(tabs, visible => {
  if (visible.length > 0 && !visible.includes(tab.value)) {
    tab.value = visible[0];
  }
}, { immediate: true });

watch(tab, () => {
  if (!loading) {
    scheduleHash();
  }
});

function push(name, line) {
  runs[name].lines.push(line);
}

// Each run has a token: a run that a newer one replaced (and so stopped) must not write over the newer one.
let runToken = 0;

async function runIn(name, token, start) {
  runs[name] = { status: "running", lines: [], result: null };
  const result = await start(line => push(name, line));
  if (token === runToken) {
    runs[name].result = result;
    runs[name].status = result.status;
  }
  return result;
}

async function run() {
  if (!jintHost) {
    return;
  }
  const source = editor.value?.getCode() ?? code.value;
  const o = normalizeOptions(options);
  const token = ++runToken;
  editor.value?.markError(null);
  const tasks = [];

  // An engine that does not run this time forgets its last output, which was for other code.
  for (const name of ["jint", "browser"]) {
    if (!targets[name]) {
      runs[name] = emptyRun();
    }
  }

  if (targets.jint) {
    tasks.push(runIn("jint", token, onConsole => jintHost.run({
      code: source,
      module: o.module,
      formatter: formatterSource,
      options: {
        strict: o.strict,
        timeoutMs: o.timeoutMs,
        maxStatements: o.maxStatements,
        memoryMb: o.memoryMb,
        maxRecursion: o.maxRecursion,
        allowEval: o.allowEval,
        culture: o.culture,
        timeZone: o.timeZone,
        webApis: o.webApis
      }
    }, onConsole)).then(result => {
      if (result.line && token === runToken) {
        editor.value?.markError(result.line);
      }
    }));
  }

  if (targets.browser) {
    tasks.push(runIn("browser", token, onConsole => browserHost.run({
      code: source,
      module: o.module,
      strict: o.strict,
      timeoutMs: o.timeoutMs,
      formatter: formatterSource
    }, onConsole)).then(() => {
      sandboxOrigin.value = browserHost.origin ?? "";
    }));
  }

  await Promise.all(tasks);
}

function stop() {
  jintHost?.stop();
  browserHost?.stop();
}

async function share() {
  await writeHash();
  try {
    await navigator.clipboard.writeText(location.href);
    shareLabel.value = "Link copied";
  } catch {
    shareLabel.value = "Copy the address bar";
  }
  setTimeout(() => { shareLabel.value = "Share"; }, 1800);
}

async function copyCSharp() {
  try {
    await navigator.clipboard.writeText(csharp.value);
    copyLabel.value = "Copied";
  } catch {
    copyLabel.value = "Copy failed";
  }
  setTimeout(() => { copyLabel.value = "Copy"; }, 1600);
}

function resetOptions() {
  Object.assign(options, defaultOptions());
}

function setAllWebApis(on) {
  options.webApis = on ? WEB_APIS.map(api => api.id) : [];
}

function toggleWebApi(id, on) {
  const set = new Set(options.webApis);
  on ? set.add(id) : set.delete(id);
  options.webApis = WEB_APIS.map(api => api.id).filter(api => set.has(api));
}

function setNumber(key, event) {
  options[key] = normalizeOptions({ ...options, [key]: event.target.value })[key];
  event.target.value = options[key];
}

function goToLine(line) {
  editor.value?.goToLine(line);
}

function statusText(name) {
  const r = runs[name];
  switch (r.status) {
    case "running": return "running";
    case "ok": return ms(r.result?.durationMs);
    case "error": return "error";
    case "timeout": return "time limit";
    case "stopped": return "stopped";
    default: return "";
  }
}

function ms(value) {
  if (typeof value !== "number") return "";
  return value < 10 ? value.toFixed(2) + " ms" : Math.round(value).toLocaleString("en-US") + " ms";
}

// A link pasted into the address bar of an open playground. The page's own writes use replaceState, which raises no
// hashchange.
async function onHashChange() {
  const state = await decodeState(location.hash);
  if (state) {
    load(state);
    run();
  }
}

onMounted(async () => {
  // eslint-disable-next-line no-undef -- defined by .vitepress/config.ts
  const build = typeof __PLAYGROUND_BUILD__ === "string" ? __PLAYGROUND_BUILD__ : "dev";
  jintHost = new JintHost(new URL(withBase(`/playground-runtime/worker.js?v=${build}`), location.href).href);
  jintHost.onStatus = status => { jintStatus.value = status; };
  jintHost.start().then(info => { jintInfo.value = info; }, () => {});
  browserHost = new BrowserHost(browserWorkerSource);

  editor.value = createEditor(editorElement.value, {
    code: "",
    onChange: value => { code.value = value; },
    onRun: () => { run(); }
  });

  const state = await decodeState(location.hash);
  if (state) {
    load(state);
    showOptions.value = Object.keys(changedOptions(state.options)).length > 0 && matchMedia("(min-width: 1280px)").matches;
  } else {
    load({ code: DEFAULT_SAMPLE.code, options: defaultOptions(), tab: "jint" });
    sampleId.value = DEFAULT_SAMPLE.id;
  }

  window.addEventListener("hashchange", onHashChange);
  run();
});

onBeforeUnmount(() => {
  clearTimeout(hashTimer);
  window.removeEventListener("hashchange", onHashChange);
  jintHost?.dispose();
  browserHost?.dispose();
  editor.value?.destroy();
});
</script>

<template>
  <div class="pg" :class="{ 'pg--options': showOptions }">
    <div class="pg-toolbar">
      <label class="pg-field">
        <span class="pg-field-label">Sample</span>
        <select :value="sampleId" aria-label="Sample" @change="loadSample($event.target.value)">
          <option v-if="!sampleId" value="">Custom</option>
          <option v-for="sample in SAMPLES" :key="sample.id" :value="sample.id">{{ sample.name }}</option>
        </select>
      </label>

      <div class="pg-run">
        <button v-if="!running" type="button" class="pg-button pg-button--brand" title="Run (Ctrl+Enter)" :disabled="!targets.jint && !targets.browser" @click="run">
          <svg viewBox="0 0 16 16" aria-hidden="true"><path d="M4 2.5v11l9-5.5z" /></svg>Run
        </button>
        <button v-else type="button" class="pg-button pg-button--stop" title="Stop the running engines" @click="stop">
          <svg viewBox="0 0 16 16" aria-hidden="true"><rect x="3.5" y="3.5" width="9" height="9" rx="1" /></svg>Stop
        </button>
        <span class="pg-targets" role="group" aria-label="Engines to run">
          <label class="pg-chip" :class="{ 'pg-chip--on': targets.jint }" title="Run in Jint, compiled to WebAssembly">
            <input v-model="targets.jint" type="checkbox"> Jint
          </label>
          <label class="pg-chip" :class="{ 'pg-chip--on': targets.browser }" :title="`Run in your browser's engine (${engine.browser || 'this browser'})`">
            <input v-model="targets.browser" type="checkbox"> {{ browserLabel }}
          </label>
        </span>
      </div>

      <div class="pg-actions">
        <button type="button" class="pg-button" title="Copy a link to this code and these options" @click="share">{{ shareLabel }}</button>
        <button type="button" class="pg-button" :class="{ 'pg-button--active': showOptions }" :aria-expanded="showOptions" aria-controls="pg-options" @click="showOptions = !showOptions">
          Options<span v-if="changedCount" class="pg-count">{{ changedCount }}</span>
        </button>
      </div>
    </div>

    <div class="pg-workspace">
      <section class="pg-pane pg-editor-pane" aria-label="Code">
        <div class="pg-pane-head">
          <span class="pg-pane-title">{{ options.module ? "main.mjs" : "script.js" }}</span>
          <span class="pg-pane-hint">{{ options.module ? "Module" : "Script" }}{{ options.strict ? ", strict" : "" }} · Ctrl+Enter to run</span>
        </div>
        <div ref="editorElement" class="pg-editor" />
      </section>

      <section class="pg-pane pg-output" aria-label="Output">
        <div class="pg-tabs" role="tablist">
          <button
            v-for="name in engines"
            :key="name"
            type="button"
            role="tab"
            class="pg-tab"
            :class="{ 'pg-tab--active': tab === name }"
            :aria-selected="tab === name"
            @click="tab = name"
          >
            <span>{{ name === "jint" ? "Jint" : browserLabel }}</span>
            <span v-if="runs[name].status !== 'idle'" class="pg-status" :class="'pg-status--' + runs[name].status">
              <span class="pg-dot" />{{ statusText(name) }}
            </span>
          </button>
          <button v-if="tabs.includes('compare')" type="button" role="tab" class="pg-tab" :class="{ 'pg-tab--active': tab === 'compare' }" :aria-selected="tab === 'compare'" @click="tab = 'compare'">
            <span>Compare</span>
            <span v-if="comparison.ready" class="pg-status" :class="comparison.same ? 'pg-status--ok' : 'pg-status--diff'">
              <span class="pg-dot" />{{ comparison.same ? "same" : comparison.differences + (comparison.differences === 1 ? " difference" : " differences") }}
            </span>
          </button>
        </div>

        <p v-if="engines.length === 0" class="pg-placeholder">Select Jint, {{ browserLabel }} or both next to Run.</p>

        <div v-for="name in engines" v-show="tab === name" :key="name" class="pg-tab-panel" role="tabpanel">
          <div class="pg-console">
            <p v-if="runs[name].status === 'idle' && name === 'jint' && jintStatus === 'loading'" class="pg-placeholder">Loading Jint…</p>
            <p v-else-if="runs[name].status === 'idle'" class="pg-placeholder">Press Run to see the output of {{ name === "jint" ? "Jint" : browserLabel }}.</p>
            <div
              v-for="(line, i) in runs[name].lines"
              :key="i"
              class="pg-line"
              :class="['pg-line--' + line.level, { 'pg-line--table': line.text.startsWith('\u250c') }]"
              :style="{ paddingInlineStart: (line.depth * 1.25 + 0.75) + 'rem' }"
            >{{ line.text }}</div>
            <div v-if="runs[name].result?.status === 'ok'" class="pg-result">
              <span class="pg-result-label">Result</span>
              <div class="pg-result-value">{{ runs[name].result.value }}</div>
            </div>
            <div v-else-if="runs[name].result" class="pg-error" role="alert">
              <span class="pg-result-label">
                {{ runs[name].result.status === "timeout" ? "Time limit" : runs[name].result.status === "stopped" ? "Stopped" : "Uncaught" }}
                <button v-if="runs[name].result.line" type="button" class="pg-link" @click="goToLine(runs[name].result.line)">
                  line {{ runs[name].result.line }}<template v-if="runs[name].result.column">, column {{ runs[name].result.column }}</template>
                </button>
              </span>
              <div class="pg-result-value">{{ runs[name].result.error }}</div>
            </div>
          </div>
          <footer class="pg-footer">
            <template v-if="name === 'jint'">
              <span v-if="jintStatus === 'failed'" class="pg-warning">Jint could not start. Building locally? Run <code>npm run playground:publish</code> in <code>docs/</code>.</span>
              <template v-else-if="jintInfo">
                <span>Jint {{ jintVersion.name }}<template v-if="jintVersion.sha"> (<a :href="`https://github.com/sebastienros/jint/commit/${jintVersion.fullSha}`" target="_blank" rel="noreferrer">{{ jintVersion.sha }}</a>)</template></span>
                <span>.NET on WebAssembly, in a worker</span>
                <span title="Time for the worker to start .NET and load Jint">started in {{ jintInfo.bootMs.toLocaleString("en-US") }} ms</span>
              </template>
              <span v-else>Starting .NET…</span>
            </template>
            <template v-else>
              <span>{{ engine.engine === "Browser" ? "This browser's engine" : engine.engine }}<template v-if="engine.browser"> ({{ engine.browser }})</template></span>
              <span title="The code runs in a Web Worker created in a sandboxed iframe: it cannot reach this site's storage or cookies. An opaque origin is not a secure context, so crypto.subtle and crypto.randomUUID are not available.">sandboxed worker<template v-if="sandboxOrigin">, origin {{ sandboxOrigin }}</template>, not a secure context</span>
            </template>
            <span v-if="runs[name].result?.durationMs != null" class="pg-footer-end">ran in {{ ms(runs[name].result.durationMs) }}</span>
          </footer>
        </div>

        <div v-if="tabs.includes('compare')" v-show="tab === 'compare'" class="pg-tab-panel" role="tabpanel">
          <div class="pg-compare">
            <p v-if="!comparison.ready" class="pg-placeholder">Run the code in both engines to compare their output.</p>
            <template v-else>
              <p class="pg-compare-summary" :class="{ 'pg-compare-summary--same': comparison.same }">
                <template v-if="comparison.same">Both engines printed the same output and result.</template>
                <template v-else>The output differs on {{ comparison.differences }} line{{ comparison.differences === 1 ? "" : "s" }}. Timings printed by <code>console.time</code> are expected to differ.</template>
              </p>
              <div class="pg-compare-grid">
                <div class="pg-compare-head">Jint</div>
                <div class="pg-compare-head">{{ browserLabel }}</div>
                <template v-for="(row, i) in comparison.rows" :key="i">
                  <div class="pg-compare-cell" :class="{ 'pg-compare-cell--diff': row.diff, 'pg-compare-cell--empty': row.left === null }">{{ row.left ?? "" }}</div>
                  <div class="pg-compare-cell" :class="{ 'pg-compare-cell--diff': row.diff, 'pg-compare-cell--empty': row.right === null }">{{ row.right ?? "" }}</div>
                </template>
              </div>
            </template>
          </div>
        </div>
      </section>

      <aside v-show="showOptions" id="pg-options" class="pg-pane pg-options" aria-label="Options">
        <div class="pg-options-head">
          <h2>Options</h2>
          <button type="button" class="pg-link" :disabled="changedCount === 0" @click="resetOptions">Reset</button>
        </div>

        <div class="pg-options-body">

          <fieldset>
            <legend>Both engines</legend>
            <div class="pg-segmented" role="radiogroup" aria-label="Source type">
              <label :class="{ 'pg-segmented--on': !options.module }"><input v-model="options.module" type="radio" :value="false"> Script</label>
              <label :class="{ 'pg-segmented--on': options.module }"><input v-model="options.module" type="radio" :value="true"> Module</label>
            </div>
            <label class="pg-check"><input v-model="options.strict" type="checkbox"> Strict mode <code>Options.Strict</code></label>
            <label class="pg-number">Time limit (ms)
              <input type="number" :min="LIMITS.timeoutMs.min" :max="LIMITS.timeoutMs.max" step="500" :value="options.timeoutMs" @change="setNumber('timeoutMs', $event)">
            </label>
            <p class="pg-hint">Jint stops a run with <a :href="withBase('/guide/constraints')">LimitExecutionTime</a>; the browser's worker is terminated.</p>
          </fieldset>

          <fieldset>
            <legend>Jint constraints <a :href="withBase('/guide/constraints')" title="Execution constraints">?</a></legend>
            <label class="pg-number">Statement limit
              <input type="number" min="0" step="1000" :value="options.maxStatements" placeholder="none" @change="setNumber('maxStatements', $event)">
            </label>
            <label class="pg-number">Memory limit (MB)
              <input type="number" min="0" step="16" :value="options.memoryMb" @change="setNumber('memoryMb', $event)">
            </label>
            <label class="pg-number">Recursion limit
              <input type="number" min="0" step="100" :value="options.maxRecursion" @change="setNumber('maxRecursion', $event)">
            </label>
            <label class="pg-check"><input v-model="options.allowEval" type="checkbox"> Allow <code>eval</code> and <code>new Function</code></label>
            <p class="pg-hint">0 means no limit.</p>
          </fieldset>

          <fieldset>
            <legend>Jint locale <a :href="withBase('/guide/internationalization')" title="Internationalization">?</a></legend>
            <label class="pg-select">Culture
              <select v-model="options.culture">
                <option v-for="culture in CULTURES" :key="culture" :value="culture">{{ culture || "Browser's" }}</option>
              </select>
            </label>
            <label class="pg-select">Time zone
              <select v-model="options.timeZone">
                <option v-for="zone in TIME_ZONES" :key="zone" :value="zone">{{ zone || "Browser's" }}</option>
              </select>
            </label>
          </fieldset>

          <fieldset>
            <legend>Jint Web APIs <a :href="withBase('/guide/web-apis')" title="Web APIs">?</a></legend>
            <div class="pg-web-apis">
              <label class="pg-check" title="The playground reads the console, so it is always installed"><input type="checkbox" checked disabled> Console</label>
              <label v-for="api in WEB_APIS" :key="api.id" class="pg-check" :title="api.hint">
                <input type="checkbox" :checked="options.webApis.includes(api.id)" @change="toggleWebApi(api.id, $event.target.checked)"> {{ api.label }}
              </label>
            </div>
            <p class="pg-hint">
              <button type="button" class="pg-link" @click="setAllWebApis(true)">All</button> ·
              <button type="button" class="pg-link" @click="setAllWebApis(false)">None</button> ·
              <button type="button" class="pg-link" @click="options.webApis = defaultOptions().webApis">Default</button>
            </p>
          </fieldset>

          <fieldset>
            <legend>
              <button type="button" class="pg-link pg-disclosure" :aria-expanded="showCSharp" @click="showCSharp = !showCSharp">{{ showCSharp ? "▾" : "▸" }} This setup in C#</button>
            </legend>
            <template v-if="showCSharp">
              <pre class="pg-csharp"><code>{{ csharp }}</code></pre>
              <button type="button" class="pg-link" @click="copyCSharp">{{ copyLabel }}</button>
            </template>
          </fieldset>
        </div>
      </aside>
    </div>
  </div>
</template>

<style scoped>
.pg {
  --pg-border: var(--vp-c-divider);
  --pg-radius: 8px;
  --pg-mono: var(--vp-font-family-mono);
  display: flex;
  flex-direction: column;
  gap: 12px;
  height: calc(100vh - var(--vp-nav-height));
  height: calc(100dvh - var(--vp-nav-height));
  min-height: 560px;
  padding: 16px 24px 24px;
  box-sizing: border-box;
}

.pg-toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 12px 20px;
}

.pg-field {
  display: flex;
  align-items: center;
  gap: 8px;
}

.pg-field-label {
  font-size: 13px;
  color: var(--vp-c-text-2);
}

select,
input[type="number"] {
  border: 1px solid var(--pg-border);
  border-radius: 6px;
  background: var(--vp-c-bg);
  color: var(--vp-c-text-1);
  font-size: 14px;
  padding: 4px 8px;
}

select:focus-visible,
input:focus-visible,
button:focus-visible {
  outline: 2px solid var(--vp-c-brand-1);
  outline-offset: 1px;
}

.pg-run {
  display: flex;
  align-items: center;
  gap: 10px;
}

.pg-actions {
  display: flex;
  gap: 8px;
  margin-inline-start: auto;
}

.pg-button {
  display: inline-flex;
  align-items: center;
  gap: 6px;
  border: 1px solid var(--pg-border);
  border-radius: 6px;
  background: var(--vp-c-bg-soft);
  color: var(--vp-c-text-1);
  font-size: 14px;
  font-weight: 500;
  padding: 5px 14px;
  cursor: pointer;
  transition: background-color 0.15s, border-color 0.15s;
}

.pg-button:hover:not(:disabled) {
  border-color: var(--vp-c-brand-1);
}

.pg-button:disabled {
  opacity: 0.5;
  cursor: not-allowed;
}

.pg-button svg {
  width: 14px;
  height: 14px;
  fill: currentColor;
}

.pg-button--brand {
  background: var(--vp-c-brand-3);
  border-color: var(--vp-c-brand-3);
  color: var(--vp-c-white);
}

.pg-button--brand:hover:not(:disabled) {
  background: var(--vp-c-brand-2);
  border-color: var(--vp-c-brand-2);
}

.pg-button--stop {
  background: var(--vp-c-danger-soft);
  border-color: var(--vp-c-danger-2);
  color: var(--vp-c-danger-1);
}

.pg-button--active {
  border-color: var(--vp-c-brand-1);
  color: var(--vp-c-brand-1);
}

.pg-count {
  display: inline-block;
  min-width: 18px;
  padding: 0 5px;
  border-radius: 9px;
  background: var(--vp-c-brand-soft);
  color: var(--vp-c-brand-1);
  font-size: 12px;
  line-height: 18px;
  text-align: center;
}

.pg-targets {
  display: inline-flex;
  gap: 6px;
}

.pg-chip {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  border: 1px solid var(--pg-border);
  border-radius: 999px;
  padding: 3px 10px;
  font-size: 13px;
  color: var(--vp-c-text-2);
  cursor: pointer;
  user-select: none;
}

.pg-chip--on {
  border-color: var(--vp-c-brand-1);
  background: var(--vp-c-brand-soft);
  color: var(--vp-c-brand-1);
}

.pg-chip input {
  accent-color: var(--vp-c-brand-1);
  margin: 0;
}

.pg-workspace {
  flex: 1;
  min-height: 0;
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
  gap: 12px;
}

.pg--options .pg-workspace {
  grid-template-columns: minmax(0, 1fr) minmax(0, 1fr) 300px;
}

.pg-pane {
  display: flex;
  flex-direction: column;
  min-height: 0;
  border: 1px solid var(--pg-border);
  border-radius: var(--pg-radius);
  background: var(--vp-c-bg);
  overflow: hidden;
}

.pg-pane-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 12px;
  height: 40px;
  padding: 0 12px;
  border-bottom: 1px solid var(--pg-border);
  background: var(--vp-c-bg-soft);
  font-size: 13px;
}

.pg-pane-title {
  font-family: var(--pg-mono);
  color: var(--vp-c-text-1);
}

.pg-pane-hint {
  color: var(--vp-c-text-3);
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
}

.pg-editor {
  flex: 1;
  min-height: 0;
}

.pg-tabs {
  display: flex;
  align-items: stretch;
  height: 40px;
  border-bottom: 1px solid var(--pg-border);
  background: var(--vp-c-bg-soft);
  overflow-x: auto;
}

.pg-tab {
  display: inline-flex;
  align-items: center;
  gap: 8px;
  padding: 0 14px;
  border: 0;
  border-bottom: 2px solid transparent;
  background: none;
  color: var(--vp-c-text-2);
  font-size: 13px;
  font-weight: 500;
  white-space: nowrap;
  cursor: pointer;
}

.pg-tab:hover {
  color: var(--vp-c-text-1);
}

.pg-tab--active {
  border-bottom-color: var(--vp-c-brand-1);
  color: var(--vp-c-text-1);
}

.pg-status {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  font-size: 12px;
  font-weight: 400;
  color: var(--vp-c-text-3);
}

.pg-dot {
  width: 7px;
  height: 7px;
  border-radius: 50%;
  background: currentColor;
}

.pg-status--ok { color: var(--vp-c-green-1, #16a34a); }
.pg-status--error,
.pg-status--diff { color: var(--vp-c-danger-1); }
.pg-status--timeout,
.pg-status--stopped { color: var(--vp-c-warning-1); }
.pg-status--running .pg-dot { animation: pg-pulse 1s ease-in-out infinite; color: var(--vp-c-brand-1); }

@keyframes pg-pulse {
  50% { opacity: 0.25; }
}

.pg-tab-panel {
  flex: 1;
  min-height: 0;
  display: flex;
  flex-direction: column;
}

.pg-console,
.pg-compare {
  flex: 1;
  min-height: 0;
  overflow: auto;
  padding: 8px 0;
  font-family: var(--pg-mono);
  font-size: 13px;
  line-height: 1.45;
}

.pg-placeholder {
  margin: 8px 12px;
  font-family: var(--vp-font-family-base);
  color: var(--vp-c-text-3);
}

.pg-line {
  padding-inline-end: 12px;
  border-bottom: 1px solid var(--vp-c-divider);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

/* console.table: box-drawing characters only join without leading. */
.pg-line--table { line-height: 1.2; padding-block: 4px; }
.pg-line--debug { color: var(--vp-c-text-2); }
.pg-line--info { color: var(--vp-c-text-1); }
.pg-line--warn { background: var(--vp-c-warning-soft); color: var(--vp-c-warning-1); }
.pg-line--error { background: var(--vp-c-danger-soft); color: var(--vp-c-danger-1); }

.pg-result,
.pg-error {
  margin: 10px 12px 4px;
  padding: 8px 12px;
  border-radius: 6px;
  border-inline-start: 3px solid var(--vp-c-brand-1);
  background: var(--vp-c-brand-soft);
}

.pg-error {
  border-inline-start-color: var(--vp-c-danger-1);
  background: var(--vp-c-danger-soft);
  color: var(--vp-c-danger-1);
}

.pg-result-label {
  display: flex;
  gap: 8px;
  font-family: var(--vp-font-family-base);
  font-size: 12px;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  opacity: 0.8;
}

.pg-result-value {
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.pg-footer {
  display: flex;
  flex-wrap: wrap;
  gap: 4px 16px;
  padding: 6px 12px;
  border-top: 1px solid var(--pg-border);
  background: var(--vp-c-bg-soft);
  color: var(--vp-c-text-3);
  font-size: 12px;
}

.pg-footer-end {
  margin-inline-start: auto;
}

.pg-footer a {
  color: var(--vp-c-brand-1);
}

.pg-warning {
  color: var(--vp-c-warning-1);
}

.pg-link {
  border: 0;
  padding: 0;
  background: none;
  color: var(--vp-c-brand-1);
  font: inherit;
  text-transform: none;
  letter-spacing: normal;
  cursor: pointer;
}

.pg-link:disabled {
  color: var(--vp-c-text-3);
  cursor: default;
}

.pg-compare-summary {
  margin: 4px 12px 10px;
  font-family: var(--vp-font-family-base);
  color: var(--vp-c-danger-1);
}

.pg-compare-summary--same {
  color: var(--vp-c-green-1, #16a34a);
}

.pg-compare-grid {
  display: grid;
  grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
}

.pg-compare-head {
  position: sticky;
  top: -8px;
  padding: 4px 12px;
  background: var(--vp-c-bg-soft);
  border-bottom: 1px solid var(--pg-border);
  font-family: var(--vp-font-family-base);
  font-size: 12px;
  font-weight: 600;
  color: var(--vp-c-text-2);
}

.pg-compare-cell {
  padding: 0 12px;
  border-bottom: 1px solid var(--vp-c-divider);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}

.pg-compare-cell:nth-child(odd) {
  border-inline-end: 1px solid var(--pg-border);
}

.pg-compare-cell--diff {
  background: var(--vp-c-danger-soft);
}

.pg-compare-cell--empty {
  background: repeating-linear-gradient(135deg, transparent 0 6px, var(--vp-c-default-soft) 6px 12px);
}

.pg-options {
  overflow-y: auto;
  padding: 0 16px 16px;
  font-size: 14px;
}

.pg-options-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  position: sticky;
  top: 0;
  z-index: 1;
  padding: 12px 0 8px;
  background: var(--vp-c-bg);
}

.pg-options-head h2 {
  margin: 0;
  padding: 0;
  border: 0;
  font-size: 16px;
  line-height: 24px;
}

.pg-options-body {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(240px, 1fr));
  gap: 0 28px;
  align-items: start;
}

fieldset {
  min-width: 0;
  margin: 0 0 14px;
  padding: 0;
  border: 0;
}

legend {
  margin-bottom: 8px;
  padding: 0;
  font-size: 12px;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  color: var(--vp-c-text-2);
}

legend a {
  margin-inline-start: 4px;
  color: var(--vp-c-brand-1);
}

.pg-check {
  display: flex;
  align-items: baseline;
  gap: 8px;
  margin: 4px 0;
  line-height: 1.4;
}

.pg-check input {
  accent-color: var(--vp-c-brand-1);
}

.pg-check code,
.pg-hint code {
  font-size: 12px;
}

.pg-number,
.pg-select {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 8px;
  margin: 6px 0;
}

.pg-number input {
  width: 110px;
}

.pg-select select {
  width: 160px;
}

.pg-segmented {
  display: inline-flex;
  margin: 2px 0 6px;
  border: 1px solid var(--pg-border);
  border-radius: 6px;
  overflow: hidden;
}

.pg-segmented label {
  padding: 3px 14px;
  font-size: 13px;
  cursor: pointer;
}

.pg-segmented input {
  position: absolute;
  opacity: 0;
  pointer-events: none;
}

.pg-segmented--on {
  background: var(--vp-c-brand-soft);
  color: var(--vp-c-brand-1);
}

.pg-segmented label:has(input:focus-visible) {
  outline: 2px solid var(--vp-c-brand-1);
  outline-offset: -2px;
}

.pg-web-apis {
  display: grid;
  grid-template-columns: 1fr 1fr;
  column-gap: 8px;
}

.pg-web-apis .pg-check {
  font-size: 13px;
}

.pg-hint {
  margin: 6px 0 0;
  font-size: 12px;
  line-height: 1.5;
  color: var(--vp-c-text-3);
}

.pg-hint a {
  color: var(--vp-c-brand-1);
}

.pg-disclosure {
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.04em;
  font-size: 12px;
}

fieldset:has(.pg-csharp) {
  grid-column: 1 / -1;
}

.pg-csharp {
  margin: 0 0 6px;
  padding: 10px;
  border-radius: 6px;
  background: var(--vp-code-block-bg);
  font-family: var(--pg-mono);
  font-size: 12px;
  line-height: 1.5;
  overflow-x: auto;
}

@media (max-width: 1279px) {
  .pg--options .pg-workspace {
    grid-template-columns: minmax(0, 1fr) minmax(0, 1fr);
  }

  .pg--options .pg-options {
    grid-column: 1 / -1;
    max-height: min(420px, 45vh);
  }
}

@media (max-width: 959px) {
  .pg {
    height: auto;
    padding: 12px 16px 16px;
  }

  .pg-workspace,
  .pg--options .pg-workspace {
    grid-template-columns: minmax(0, 1fr);
  }

  .pg-editor-pane {
    height: 50vh;
    min-height: 280px;
  }

  .pg-output {
    height: 60vh;
    min-height: 320px;
  }

  .pg--options .pg-options {
    max-height: none;
  }

  .pg-actions {
    margin-inline-start: 0;
  }
}
</style>
