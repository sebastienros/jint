// The Jint worker of the playground. The page (docs/.vitepress/theme/playground/jint-host.js) creates it as a module
// worker, keeps it for every run, and terminates it to stop a run that does not stop by itself.
//
// Page -> worker: { type: "run", id, request }
// Worker -> page: { type: "ready", version, bootMs } once, { type: "fatal", message } if .NET cannot start,
//                 { type: "console", id, level, depth, text } while a run prints, { type: "done", id, result, fatal }.
//                 fatal is true when the .NET runtime itself failed, and the page then replaces the worker.
const started = performance.now();
// The page appends ?v=<build> to this script's URL; dotnet.js gets the same, so that a new deployment is not loaded
// half from the cache. The other assets are verified against the hashes dotnet.js carries.
const { dotnet } = await import("./_framework/dotnet.js" + new URL(import.meta.url).search);
let currentId = 0;

const exportsPromise = (async () => {
  const runtime = await dotnet.create();
  runtime.setModuleImports("playground", {
    console: (level, depth, text) => postMessage({ type: "console", id: currentId, level, depth, text })
  });
  const assemblyExports = await runtime.getAssemblyExports(runtime.getConfig().mainAssemblyName);
  return assemblyExports.Jint.Playground.PlaygroundExports;
})();

exportsPromise.then(
  exports => postMessage({ type: "ready", version: exports.Version(), bootMs: Math.round(performance.now() - started) }),
  error => postMessage({ type: "fatal", message: String(error?.message ?? error) }));

// Runs are serialized: the page sends one at a time, and a queue keeps that true if it does not.
let queue = Promise.resolve();

self.onmessage = ({ data }) => {
  if (data?.type !== "run") {
    return;
  }

  queue = queue.then(async () => {
    const exports = await exportsPromise;
    currentId = data.id;
    let result;
    let fatal = false;
    try {
      result = JSON.parse(await exports.Run(JSON.stringify(data.request)));
    } catch (error) {
      // Run catches every engine exception, so this is the .NET runtime itself failing: the page replaces the worker.
      fatal = true;
      result = { status: "error", error: "The playground failed: " + String(error?.message ?? error) };
    }
    postMessage({ type: "done", id: data.id, result, fatal });
  });
};
