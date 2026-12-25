// Runs code in Jint, compiled to WebAssembly, in a Web Worker (Jint.Playground/wwwroot/worker.js).
//
// .NET takes a moment to start, so the worker is created once and kept for every run; each run still gets a new
// Engine. A run that does not end by itself - a loop between two constraint checks, a hung host call - is ended by
// terminating the worker, and a new one is started at once for the next run.

const BACKSTOP_MS = 2500;

export class JintHost {
  /** @param {string} workerUrl The URL of worker.js, next to its _framework folder. */
  constructor(workerUrl) {
    this.workerUrl = workerUrl;
    this.worker = null;
    this.ready = null;
    this.info = null;
    this.nextId = 1;
    this.current = null;
    this.onStatus = () => {};
  }

  /** Starts the worker if it is not running, and resolves with { version, bootMs } once .NET has started. */
  start() {
    if (this.ready) {
      return this.ready;
    }

    const worker = new Worker(this.workerUrl, { type: "module" });
    this.worker = worker;
    this.onStatus("loading");
    this.ready = new Promise((resolve, reject) => {
      worker.onmessage = ({ data }) => {
        if (data.type === "ready") {
          this.info = { version: data.version, bootMs: data.bootMs };
          this.onStatus("ready");
          resolve(this.info);
        } else if (data.type === "fatal") {
          this.onStatus("failed");
          reject(new Error(data.message));
        } else {
          this.receive(data);
        }
      };
      worker.onerror = event => {
        event.preventDefault?.();
        this.onStatus("failed");
        reject(new Error(event.message || "The Jint worker could not be loaded."));
        this.finish({ status: "error", error: "The Jint worker failed: " + (event.message || "unknown error") });
      };
    });
    // A rejection is reported by run(); this keeps it from being unhandled when nothing runs.
    this.ready.catch(() => {});
    return this.ready;
  }

  /**
   * Runs one request. onConsole receives { level, depth, text } as the code prints; the promise resolves with the
   * result ({ status, value, error, line, column, pending, durationMs }), never rejects.
   */
  async run(request, onConsole) {
    this.stop();
    try {
      await this.start();
    } catch (error) {
      return { status: "error", error: "Jint could not start: " + error.message };
    }

    const id = this.nextId++;
    return new Promise(resolve => {
      const backstop = setTimeout(() => {
        this.restart();
        this.finish({ status: "timeout", error: `The run did not stop within its time limit (${request.options.timeoutMs} ms) and its worker was terminated.` });
      }, request.options.timeoutMs + BACKSTOP_MS);
      this.current = { id, onConsole, resolve, backstop };
      this.worker.postMessage({ type: "run", id, request });
    });
  }

  /** Ends the current run, if any, by terminating the worker. */
  stop() {
    if (this.current) {
      this.restart();
      this.finish({ status: "stopped", error: "The run was stopped." });
    }
  }

  restart() {
    this.worker?.terminate();
    this.worker = null;
    this.ready = null;
    this.start();
  }

  receive(data) {
    const current = this.current;
    if (!current || data.id !== current.id) {
      return;
    }
    if (data.type === "console") {
      current.onConsole({ level: data.level, depth: data.depth, text: data.text });
    } else if (data.type === "done") {
      this.finish(data.result);
      if (data.fatal) {
        this.restart();
      }
    }
  }

  finish(result) {
    const current = this.current;
    if (!current) {
      return;
    }
    this.current = null;
    clearTimeout(current.backstop);
    current.resolve(result);
  }

  dispose() {
    this.stop();
    this.worker?.terminate();
    this.worker = null;
    this.ready = null;
  }
}
