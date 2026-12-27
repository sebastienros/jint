// The state of the playground - the code, the options and the selected output tab - and its encoding in the URL
// fragment, so that a link opens the same code with the same options. Pure functions without a DOM, tested by
// docs/tests/playground.test.mjs.

/** The Web APIs a visitor can install in Jint, in the order they are shown. Console is always installed. */
export const WEB_APIS = [
  { id: "Timers", label: "Timers", hint: "setTimeout, setInterval, queueMicrotask" },
  { id: "Encoding", label: "Encoding", hint: "TextEncoder, TextDecoder" },
  { id: "Base64", label: "Base64", hint: "atob, btoa" },
  { id: "StructuredClone", label: "structuredClone" },
  { id: "Url", label: "URL", hint: "URL, URLSearchParams" },
  { id: "Events", label: "Events", hint: "EventTarget, Event, AbortController" },
  { id: "Crypto", label: "Crypto", hint: "crypto.getRandomValues, randomUUID, subtle" },
  { id: "Performance", label: "Performance", hint: "performance.now, marks and measures" },
  { id: "Files", label: "Files", hint: "Blob, File" },
  { id: "Streams", label: "Streams", hint: "ReadableStream, WritableStream, TransformStream" },
  { id: "Compression", label: "Compression", hint: "CompressionStream, DecompressionStream" },
  { id: "Messaging", label: "Messaging", hint: "MessageChannel, BroadcastChannel" },
  { id: "Scheduler", label: "Scheduler", hint: "scheduler.postTask, scheduler.yield" },
  { id: "IdleCallback", label: "Idle callbacks", hint: "requestIdleCallback" },
  { id: "Navigator", label: "Navigator", hint: "navigator" },
  { id: "GlobalEvents", label: "Global events", hint: "globalThis as an EventTarget" },
  { id: "WebLocks", label: "Web Locks", hint: "navigator.locks" },
  { id: "Storage", label: "Storage", hint: "localStorage, sessionStorage (in memory)" },
  { id: "IndexedDb", label: "IndexedDB", hint: "indexedDB (in memory)" }
];
// Fetch is not offered: Jint's fetch throws PlatformNotSupportedException on browser WebAssembly.

/** Jint's WebApiFeatures.Default, without Console and Reporting, which the playground installs itself. */
const DEFAULT_WEB_APIS = ["Timers", "Encoding", "Base64", "StructuredClone", "Url", "Events", "Crypto", "Performance", "Files", "Streams", "Compression", "Messaging", "Scheduler", "IdleCallback", "Navigator", "GlobalEvents", "WebLocks"];

export const CULTURES = ["", "en-US", "en-GB", "fr-FR", "de-DE", "es-ES", "it-IT", "pt-BR", "nl-NL", "sv-SE", "pl-PL", "ru-RU", "tr-TR", "ar-EG", "he-IL", "hi-IN", "th-TH", "zh-CN", "zh-TW", "ja-JP", "ko-KR"];

export const TIME_ZONES = ["", "UTC", "America/Los_Angeles", "America/New_York", "America/Sao_Paulo", "Europe/London", "Europe/Paris", "Europe/Berlin", "Africa/Cairo", "Asia/Kolkata", "Asia/Shanghai", "Asia/Tokyo", "Australia/Sydney", "Pacific/Auckland"];

export const LIMITS = {
  timeoutMs: { min: 100, max: 60000 },
  maxStatements: { min: 0, max: 1e9 },
  memoryMb: { min: 0, max: 4096 },
  maxRecursion: { min: 0, max: 100000 }
};

export const TABS = ["jint", "browser", "compare"];

/** The options of a new playground. Every key of an options object is one of these. */
export function defaultOptions() {
  return {
    module: false,
    strict: false,
    timeoutMs: 5000,
    maxStatements: 0,
    memoryMb: 0,
    maxRecursion: 0,
    allowEval: true,
    culture: "",
    timeZone: "",
    webApis: [...DEFAULT_WEB_APIS]
  };
}

function clampInteger(value, { min, max }, fallback) {
  const number = typeof value === "number" ? value : typeof value === "string" && value.trim() !== "" ? Number(value) : NaN;
  if (!Number.isFinite(number)) {
    return fallback;
  }
  return Math.min(max, Math.max(min, Math.round(number)));
}

/**
 * Options read from anywhere - a link, a form - made safe to use: unknown keys dropped, wrong types replaced by the
 * default, numbers clamped to LIMITS, cultures and time zones restricted to the lists, Web APIs to WEB_APIS.
 */
export function normalizeOptions(raw) {
  const defaults = defaultOptions();
  const source = raw !== null && typeof raw === "object" ? raw : {};
  const options = { ...defaults };
  for (const key of ["module", "strict", "allowEval"]) {
    if (typeof source[key] === "boolean") {
      options[key] = source[key];
    }
  }
  for (const key of Object.keys(LIMITS)) {
    options[key] = clampInteger(source[key], LIMITS[key], defaults[key]);
  }
  if (CULTURES.includes(source.culture)) {
    options.culture = source.culture;
  }
  if (TIME_ZONES.includes(source.timeZone)) {
    options.timeZone = source.timeZone;
  }
  if (Array.isArray(source.webApis)) {
    options.webApis = WEB_APIS.map(api => api.id).filter(id => source.webApis.includes(id));
  }
  return options;
}

function sameList(a, b) {
  return a.length === b.length && a.every((item, i) => item === b[i]);
}

/** The options that differ from the defaults: what a link stores, and what the Options button counts. */
export function changedOptions(options) {
  const defaults = defaultOptions();
  const changed = {};
  for (const key of Object.keys(defaults)) {
    const value = options[key];
    if (Array.isArray(value) ? !sameList(value, defaults[key]) : value !== defaults[key]) {
      changed[key] = value;
    }
  }
  return changed;
}

function toBase64Url(bytes) {
  let binary = "";
  for (let i = 0; i < bytes.length; i += 0x8000) {
    binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  }
  return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

function fromBase64Url(text) {
  const base64 = text.replace(/-/g, "+").replace(/_/g, "/");
  const binary = atob(base64 + "=".repeat((4 - base64.length % 4) % 4));
  const bytes = new Uint8Array(binary.length);
  for (let i = 0; i < binary.length; i++) {
    bytes[i] = binary.charCodeAt(i);
  }
  return bytes;
}

async function pipe(bytes, stream) {
  const writer = stream.writable.getWriter();
  // Corrupt input fails the readable side, which is awaited below; the writer's own promises would fail unobserved.
  writer.write(bytes).catch(() => {});
  writer.close().catch(() => {});
  return new Uint8Array(await new Response(stream.readable).arrayBuffer());
}

// The format version, first in the fragment, so that a future format can still read today's links.
const PREFIX = "v1.";

/**
 * The state as a URL fragment, without the "#": "v1." and the base64url of the raw-deflated JSON
 * { c: code, o: changed options, t: tab }. Options equal to their default and the default tab are left out.
 */
export async function encodeState({ code, options, tab }) {
  const json = { c: code };
  const changed = changedOptions(normalizeOptions(options));
  if (Object.keys(changed).length > 0) {
    json.o = changed;
  }
  if (tab && tab !== TABS[0] && TABS.includes(tab)) {
    json.t = tab;
  }
  const bytes = new TextEncoder().encode(JSON.stringify(json));
  return PREFIX + toBase64Url(await pipe(bytes, new CompressionStream("deflate-raw")));
}

/** Reads a fragment written by encodeState, with or without its "#". Returns null for anything else. */
export async function decodeState(hash) {
  if (typeof hash !== "string") {
    return null;
  }
  const text = hash.startsWith("#") ? hash.slice(1) : hash;
  if (!text.startsWith(PREFIX)) {
    return null;
  }
  try {
    const bytes = await pipe(fromBase64Url(text.slice(PREFIX.length)), new DecompressionStream("deflate-raw"));
    const json = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(bytes));
    if (json === null || typeof json !== "object" || typeof json.c !== "string") {
      return null;
    }
    return {
      code: json.c,
      options: normalizeOptions(json.o),
      tab: TABS.includes(json.t) ? json.t : TABS[0]
    };
  } catch {
    return null;
  }
}

/** The C# that builds an engine with these options and runs code as the playground does. */
export function toCSharp(options) {
  const o = normalizeOptions(options);
  const lines = [];
  if (o.strict) lines.push("options.Strict = true;");
  // Always on in the playground: without it, toString() of a function gives "[native code]" in the copied code.
  lines.push("options.RetainFunctionSourceText = true;");
  lines.push(`options.LimitExecutionTime(TimeSpan.FromMilliseconds(${o.timeoutMs}));`);
  if (o.maxStatements > 0) lines.push(`options.LimitStatements(${o.maxStatements});`);
  if (o.memoryMb > 0) lines.push(`options.LimitMemory(${o.memoryMb}L * 1024 * 1024);`);
  if (o.maxRecursion > 0) lines.push(`options.Constraints.MaxRecursionDepth = ${o.maxRecursion};`);
  if (!o.allowEval) lines.push("options.Host.StringCompilationAllowed = false;");
  if (o.culture) lines.push(`options.Culture = CultureInfo.GetCultureInfo("${o.culture}");`);
  if (o.timeZone) lines.push(`options.TimeZone = TimeZoneInfo.FindSystemTimeZoneById("${o.timeZone}");`);
  const features = ["Console", ...o.webApis].map(id => "WebApiFeatures." + id);
  const wrapped = [];
  for (let i = 0; i < features.length; i += 3) {
    wrapped.push(features.slice(i, i + 3).join(" | "));
  }
  lines.push("options.UseWebApis(" + wrapped.join("\n    | ") + ");");
  lines.push("options.UseConsole(Console.Out);");

  const body = lines.join("\n").replace(/^/gm, "    ");
  const run = o.module
    ? 'engine.Modules.Add("main", code);\nvar result = await engine.Modules.ImportAsync("main");'
    : "var result = await engine.EvaluateAsync(code);";
  const usings = (o.culture ? "using System.Globalization;\n" : "") + "using Jint;\nusing Jint.WebApi;\n";
  return `${usings}\nusing var engine = new Engine(options =>\n{\n${body}\n});\n\n${run}\n`;
}
