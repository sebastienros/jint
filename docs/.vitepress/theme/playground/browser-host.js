// Runs code in the browser's own JavaScript engine (V8 in Chrome and Edge), isolated from the site.
//
// The code runs in a Worker created from a Blob inside an <iframe sandbox="allow-scripts">: the iframe has an opaque
// origin, so the worker it creates has one too. A link can carry code that runs as soon as the page opens, and that
// code must not reach the site's storage, cookies or DOM. The worker also keeps the page responsive, and a run that
// does not end is stopped by removing the iframe, which terminates its worker.

const BACKSTOP_MS = 300;

// The iframe's script: it creates one worker per run from the worker source, and relays messages both ways.
function frameDocument(workerSource) {
  // JSON in a <script> element: "<" is escaped so that the source cannot close the element.
  const source = JSON.stringify(workerSource).replace(/</g, "\\u003c");
  return `<!doctype html><meta charset="utf-8"><script>
const url = URL.createObjectURL(new Blob([${source}], { type: "text/javascript" }));
let worker = null;
addEventListener("message", event => {
  if (event.source !== parent || !event.data || event.data.type !== "run") return;
  const id = event.data.id;
  if (worker) worker.terminate();
  worker = new Worker(url);
  const current = worker;
  worker.onmessage = message => {
    parent.postMessage(message.data, "*");
    // A run is over at "done": an interval it left behind must not keep running.
    if (message.data && message.data.type === "done") {
      current.terminate();
      if (worker === current) worker = null;
    }
  };
  worker.onerror = error => {
    error.preventDefault();
    parent.postMessage({ type: "done", id, result: { status: "error", error: "Uncaught " + error.message } }, "*");
  };
  worker.postMessage(event.data);
});
parent.postMessage({ type: "frame-ready", origin: self.origin }, "*");
</script>`;
}

export class BrowserHost {
  /** @param {string} workerSource The source of runtime/browser-worker.js. */
  constructor(workerSource) {
    this.workerSource = workerSource;
    this.frame = null;
    this.ready = null;
    this.nextId = 1;
    this.current = null;
    this.listener = event => this.receive(event);
  }

  start() {
    if (this.ready) {
      return this.ready;
    }

    window.addEventListener("message", this.listener);
    const frame = document.createElement("iframe");
    frame.setAttribute("sandbox", "allow-scripts");
    frame.setAttribute("aria-hidden", "true");
    frame.setAttribute("tabindex", "-1");
    frame.title = "Browser engine sandbox";
    frame.style.cssText = "position:absolute;width:0;height:0;border:0;visibility:hidden";
    this.frame = frame;
    this.ready = new Promise(resolve => {
      this.onFrameReady = resolve;
    });
    frame.srcdoc = frameDocument(this.workerSource);
    document.body.appendChild(frame);
    return this.ready;
  }

  /** Same contract as JintHost.run; request is { code, module, strict, timeoutMs, formatter }. */
  async run(request, onConsole) {
    this.stop();
    await this.start();
    const id = this.nextId++;
    return new Promise(resolve => {
      const backstop = setTimeout(() => {
        this.kill();
        this.finish({ status: "timeout", error: `The run did not stop within its time limit (${request.timeoutMs} ms) and its worker was terminated.` });
      }, request.timeoutMs + BACKSTOP_MS);
      this.current = { id, onConsole, resolve, backstop };
      this.frame.contentWindow.postMessage({ type: "run", id, request }, "*");
    });
  }

  stop() {
    if (this.current) {
      this.kill();
      this.finish({ status: "stopped", error: "The run was stopped." });
    }
  }

  kill() {
    this.frame?.remove();
    this.frame = null;
    this.ready = null;
  }

  receive(event) {
    if (!this.frame || event.source !== this.frame.contentWindow) {
      return;
    }
    const data = event.data;
    if (data?.type === "frame-ready") {
      this.origin = data.origin;
      this.onFrameReady?.();
      return;
    }
    const current = this.current;
    if (!current || data?.id !== current.id) {
      return;
    }
    if (data.type === "console") {
      current.onConsole({ level: String(data.level), depth: Number(data.depth) || 0, text: String(data.text) });
    } else if (data.type === "done") {
      this.finish(data.result ?? { status: "error", error: "No result." });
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
    this.kill();
    window.removeEventListener("message", this.listener);
  }
}

/** The name of the browser's engine, from its user agent: V8 for Chrome and Edge. */
export function browserEngine() {
  if (typeof navigator === "undefined") {
    return { engine: "Browser", browser: "" };
  }
  const brands = navigator.userAgentData?.brands?.map(b => b.brand) ?? [];
  const ua = navigator.userAgent;
  const version = name => (ua.match(new RegExp(name + "/(\\d+)")) || [])[1];
  if (brands.includes("Microsoft Edge") || /Edg\//.test(ua)) return { engine: "V8", browser: "Edge " + (version("Edg") ?? "") };
  if (/Firefox\//.test(ua)) return { engine: "SpiderMonkey", browser: "Firefox " + (version("Firefox") ?? "") };
  if (brands.includes("Google Chrome") || /Chrome\//.test(ua)) return { engine: "V8", browser: "Chrome " + (version("Chrome") ?? "") };
  if (/Safari\//.test(ua)) return { engine: "JavaScriptCore", browser: "Safari " + (version("Version") ?? "") };
  return { engine: "Browser", browser: "" };
}
