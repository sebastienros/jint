// Runs code in Jint, compiled to WebAssembly, in a Web Worker (Jint.Playground/wwwroot/worker.js).
//
// .NET takes a moment to start, so the worker is created once and kept for every run; each run still gets a new
// Engine. A run that does not end by itself - a loop between two constraint checks, a hung host call - is ended by
// terminating the worker, and a new one is started at once for the next run.
import { Host } from "./host.js";

export class JintHost extends Host {
  backstopMs = 2500;
  worker = null;
  ready = null;
  onStatus = () => {};

  /** @param {string} workerUrl The URL of worker.js, next to its _framework folder. */
  constructor(workerUrl) {
    super();
    this.workerUrl = workerUrl;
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
          this.onStatus("ready");
          resolve({ version: data.version, bootMs: data.bootMs });
        } else if (data.type === "fatal") {
          this.onStatus("failed");
          reject(new Error(data.message));
        } else {
          this.receive(data);
          if (data.type === "done" && data.fatal) {
            this.kill();
          }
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

  post(message) {
    this.worker.postMessage(message);
  }

  kill() {
    this.worker?.terminate();
    this.ready = null;
    this.start();
  }
}
