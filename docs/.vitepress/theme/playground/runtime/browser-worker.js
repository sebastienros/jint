// The browser-engine worker of the playground: runs the editor's code in the browser's own JavaScript engine (V8 in
// Chrome and Edge). browser-host.js turns this file into a Blob worker created inside a sandboxed iframe, so the code
// runs with an opaque origin - no access to the site's storage or cookies - on a thread the page can terminate. One
// worker runs one request, so every run starts from fresh globals, as every Jint run starts from a new engine.
//
// It mirrors Jint.Playground/PlaygroundRunner.cs: the same formatter prints the values, console methods behave as
// Jint's console does (same labels, same messages), uncaught errors are printed as "Uncaught ...", and the run ends
// when no timer, interval or fetch is pending, or at the time limit.
//
// Host -> worker: { type: "run", id, request: { code, module, strict, timeoutMs, formatter } }
// Worker -> host: { type: "console", id, level, depth, text }, then { type: "done", id, result }.
self.onmessage = ({ data }) => {
  if (data && data.type === "run") {
    run(data.id, data.request);
  }
};

async function run(id, request) {
  const nativeSetTimeout = self.setTimeout;
  const nativeClearTimeout = self.clearTimeout;
  const nativeSetInterval = self.setInterval;
  const nativeClearInterval = self.clearInterval;
  const nativeFetch = self.fetch;
  const nativeEval = self.eval;
  const now = () => performance.now();
  const started = now();
  const MAX_CONSOLE_LINES = 5000;

  let lines = 0;
  function post(level, depth, text) {
    if (lines > MAX_CONSOLE_LINES) {
      return;
    }
    if (++lines > MAX_CONSOLE_LINES) {
      postMessage({ type: "console", id, level: "warn", depth: 0, text: "The console printed more than 5,000 lines: the rest is not shown." });
      return;
    }
    postMessage({ type: "console", id, level, depth, text });
  }

  let formatter;
  try {
    formatter = (0, nativeEval)(request.formatter);
  } catch (error) {
    postMessage({ type: "done", id, result: { status: "error", error: "The formatter failed: " + error } });
    return;
  }

  // console, as Jint's ConsoleInstance prints it.
  let depth = 0;
  const counts = new Map();
  const timers = new Map();
  const label = value => value === undefined ? "default" : String(value);
  const duration = start => Math.round((now() - start) * 1000) / 1000 + "ms";
  const log = level => (...args) => {
    if (args.length > 0) {
      post(level, depth, formatter.formatArgs(args));
    }
  };
  const group = (...args) => {
    post("log", depth, args.length === 0 ? "console.group" : formatter.formatArgs(args));
    depth++;
  };
  const playgroundConsole = {
    log: log("log"),
    debug: log("debug"),
    info: log("info"),
    warn: log("warn"),
    error: log("error"),
    trace: log("log"),
    dir: (...args) => post("log", depth, formatter.inspect(args[0])),
    dirxml: log("log"),
    assert: (condition, ...data) => {
      if (!condition) {
        post("error", depth, data.length === 0 ? "Assertion failed" : "Assertion failed: " + formatter.formatArgs(data));
      }
    },
    table: (...args) => {
      if (args.length > 0) {
        post("log", depth, args.length === 1 ? formatter.formatTable(args[0]) : formatter.formatTable(args[0], args[1]));
      }
    },
    group,
    groupCollapsed: group,
    groupEnd: () => {
      depth = Math.max(0, depth - 1);
    },
    count: value => {
      const key = label(value);
      const count = (counts.get(key) ?? 0) + 1;
      counts.set(key, count);
      post("info", depth, key + ": " + count);
    },
    countReset: value => {
      const key = label(value);
      if (counts.has(key)) {
        counts.set(key, 0);
      } else {
        post("warn", depth, "Count for '" + key + "' does not exist");
      }
    },
    time: value => {
      const key = label(value);
      if (timers.has(key)) {
        post("warn", depth, "Timer '" + key + "' already exists");
      } else {
        timers.set(key, now());
      }
    },
    timeLog: (value, ...data) => {
      const key = label(value);
      if (!timers.has(key)) {
        post("warn", depth, "Timer '" + key + "' does not exist");
      } else {
        const text = key + ": " + duration(timers.get(key));
        post("log", depth, data.length === 0 ? text : formatter.formatArgs([text, ...data]));
      }
    },
    timeEnd: value => {
      const key = label(value);
      if (!timers.has(key)) {
        post("warn", depth, "Timer '" + key + "' does not exist");
      } else {
        post("log", depth, key + ": " + duration(timers.get(key)));
        timers.delete(key);
      }
    },
    timeStamp: (...args) => {
      if (args.length > 0) {
        post("log", depth, formatter.formatArgs(args));
      }
    }
  };
  Object.defineProperty(self, "console", { value: playgroundConsole, writable: true, configurable: true, enumerable: false });

  // Pending work: the run is over when none is left. A timer is pending until it fires or is cleared, an interval
  // until it is cleared, a fetch until it settles.
  const pending = new Set();
  let onIdle = null;
  const checkIdle = () => nativeSetTimeout(() => {
    if (pending.size === 0 && onIdle) {
      onIdle();
    }
  }, 0);
  const callback = (handler, args) => typeof handler === "function" ? () => handler(...args) : () => (0, nativeEval)(String(handler));
  self.setTimeout = (handler, delay, ...args) => {
    const invoke = callback(handler, args);
    const timer = nativeSetTimeout(() => {
      pending.delete(timer);
      try {
        invoke();
      } finally {
        checkIdle();
      }
    }, delay);
    pending.add(timer);
    return timer;
  };
  self.clearTimeout = timer => {
    nativeClearTimeout(timer);
    if (pending.delete(timer)) checkIdle();
  };
  self.setInterval = (handler, delay, ...args) => {
    const timer = nativeSetInterval(callback(handler, args), delay);
    pending.add(timer);
    return timer;
  };
  self.clearInterval = timer => {
    nativeClearInterval(timer);
    if (pending.delete(timer)) checkIdle();
  };
  if (nativeFetch) {
    self.fetch = (...args) => {
      const token = {};
      pending.add(token);
      return nativeFetch(...args).finally(() => {
        pending.delete(token);
        checkIdle();
      });
    };
  }

  self.addEventListener("error", event => {
    event.preventDefault();
    post("error", 0, "Uncaught " + formatter.formatError(event.error !== undefined ? event.error : event.message));
  });
  self.addEventListener("unhandledrejection", event => {
    event.preventDefault();
    post("error", 0, "Uncaught (in promise) " + formatter.formatError(event.reason));
  });

  const result = { status: "ok" };
  const timeLeft = () => request.timeoutMs - (now() - started);
  try {
    let value;
    if (request.module) {
      value = await import("data:text/javascript;charset=utf-8," + encodeURIComponent(request.code));
    } else {
      value = (0, nativeEval)((request.strict ? "\"use strict\";" : "") + request.code);
      if (value !== null && (typeof value === "object" || typeof value === "function") && value instanceof Promise) {
        value = await value;
      }
    }
    result.value = formatter.inspect(value);
  } catch (error) {
    // An error thrown by the script is its result, and the event loop goes on - timers still fire.
    result.status = "error";
    result.error = formatter.formatError(error);
  }

  // One macrotask first, so that a rejection nobody handled is reported before the run can end.
  await new Promise(resolve => nativeSetTimeout(resolve, 0));
  const idle = pending.size === 0 || await new Promise(resolve => {
    onIdle = () => resolve(true);
    nativeSetTimeout(() => resolve(pending.size === 0), Math.max(0, timeLeft()));
    checkIdle();
  });
  if (!idle) {
    result.pending = true;
  }
  if (!idle && result.status === "ok") {
    result.status = "timeout";
    result.error = "The run was stopped after " + request.timeoutMs + " ms with tasks still pending (a setInterval?).";
  }

  result.durationMs = now() - started;
  postMessage({ type: "done", id, result });
}
