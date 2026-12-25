// The samples of the playground's sample menu. Each one shows something about Jint, and runs in both engines.

export const SAMPLES = [
  {
    id: "hello",
    name: "Hello, Jint",
    code: `// Edit the code, then press Run (Ctrl+Enter or Cmd+Enter).
// The same code runs in Jint (in .NET, compiled to WebAssembly) and in the browser's engine.

const greet = name => \`Hello, \${name}!\`;
console.log(greet("Jint"));

const numbers = [3, 1, 4, 1, 5, 9, 2, 6];
console.log("sorted:", numbers.toSorted((a, b) => a - b));
console.log("unique:", new Set(numbers));
console.table(numbers.slice(0, 3).map(n => ({ n, square: n * n })));

// The value of the last expression is the result.
({ engine: "Jint", answer: 6 * 7 });
`
  },
  {
    id: "classes",
    name: "Classes and iterators",
    code: `class Vector {
  #x; #y;
  constructor(x, y) { this.#x = x; this.#y = y; }
  get length() { return Math.hypot(this.#x, this.#y); }
  add(other) { return new Vector(this.#x + other.#x, this.#y + other.#y); }
  *[Symbol.iterator]() { yield this.#x; yield this.#y; }
  toString() { return \`(\${this.#x}, \${this.#y})\`; }
  static zero = new Vector(0, 0);
}

const v = new Vector(3, 4).add(Vector.zero);
console.log(\`\${v} has length \${v.length}\`);
console.log("spread:", [...v]);

function* fibonacci() {
  let [a, b] = [0, 1];
  while (true) { yield a; [a, b] = [b, a + b]; }
}
console.log(Iterator.from(fibonacci()).filter(n => n % 2 === 0).take(8).toArray());

const grouped = Object.groupBy(["apple", "avocado", "banana", "cherry"], word => word[0]);
grouped;
`
  },
  {
    id: "async",
    name: "Promises and timers",
    code: `// Jint runs timers and promise jobs as the browser does: microtasks first, then due timers.
const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

setTimeout(() => console.log("timeout 0"), 0);
queueMicrotask(() => console.log("microtask"));
Promise.resolve().then(() => console.log("promise job"));
console.log("synchronous");

async function countdown(from) {
  for (let i = from; i > 0; i--) {
    console.log(i);
    await sleep(100);
  }
  return "lift-off";
}

// A promise as the result is awaited.
countdown(3);
`
  },
  {
    id: "intl",
    name: "Dates and Intl",
    code: `// Change the culture and the time zone in the options: they apply to Jint.
// The browser's engine uses your browser's settings.
// The time zone name in toString() comes from .NET's TimeZoneInfo, which on WebAssembly knows abbreviations only.
const date = new Date(Date.UTC(2025, 2, 14, 15, 9, 26));

console.log(date.toString());
console.log(date.toLocaleString());
console.log((1234567.891).toLocaleString());
console.log(new Intl.NumberFormat("de-DE", { style: "currency", currency: "EUR" }).format(1234.5));
console.log(new Intl.DateTimeFormat("ja-JP", { dateStyle: "full", timeZone: "Asia/Tokyo" }).format(date));
console.log(new Intl.RelativeTimeFormat("en", { numeric: "auto" }).format(-1, "day"));
console.log(new Intl.ListFormat("en", { type: "conjunction" }).format(["Jint", "Acornima", ".NET"]));

Intl.DateTimeFormat().resolvedOptions();
`
  },
  {
    id: "modules",
    name: "Modules and top-level await",
    options: { module: true },
    code: `// "Source type" is set to Module in the options: import, export and top-level await are allowed.
export const answer = await Promise.resolve(42);

export function describe() {
  return \`The answer is \${answer}\`;
}

console.log(describe());
console.log("import.meta is an object:", typeof import.meta);

// The result of a module is its namespace object.
`
  },
  {
    id: "web-apis",
    name: "Web APIs",
    code: `// Jint ships opt-in Web APIs; the ones checked in the options are installed.
const bytes = new TextEncoder().encode("Jint ❤ .NET");
console.log(bytes);
console.log(new TextDecoder().decode(bytes));

const url = new URL("https://example.com/search?q=jint&lang=en");
url.searchParams.append("page", "2");
console.log(url.href);

const clone = structuredClone({ when: new Date(0), tags: new Set(["a", "b"]) });
console.log(clone);

console.log(btoa("hello"), atob("aGVsbG8="));
console.log(crypto.getRandomValues(new Uint32Array(4)).length);

const controller = new AbortController();
controller.signal.addEventListener("abort", () => console.log("aborted:", controller.signal.reason.name));
controller.abort();
`
  },
  {
    id: "errors",
    name: "Errors",
    code: `try {
  null.property;
} catch (error) {
  console.log(error instanceof TypeError, error.name);
}

const error = new Error("outer", { cause: new RangeError("inner") });
console.log(error.cause);

// An error thrown by a timer callback is reported and the run goes on.
setTimeout(() => { throw new Error("from a timer"); }, 10);
Promise.reject(new Error("nobody handles this"));

// An uncaught error is the result of the script, and its line is marked for Jint.
// The event loop goes on: the timer above still fires.
function deep(n) { return n === 0 ? undefined.x : deep(n - 1); }
deep(3);
`
  },
  {
    id: "limits",
    name: "Execution limits",
    code: `// An endless loop: Jint stops it with LimitExecutionTime (the "Time limit" option),
// the browser's engine is stopped by terminating its worker.
// Try the statement limit or the recursion limit in the options too.
let i = 0;
while (true) {
  i++;
}
`
  }
];

export const DEFAULT_SAMPLE = SAMPLES[0];
