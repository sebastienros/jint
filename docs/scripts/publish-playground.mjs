// Publishes Jint.Playground (Jint compiled to WebAssembly) into public/playground-runtime/, where the playground page
// (playground.md) loads its worker from. Run it before `npm run dev` or `npm run build`; extra arguments are passed to
// `dotnet publish`, for instance `npm run playground:publish -- -p:SomeProperty=value`.
import { spawnSync } from "node:child_process";
import { cpSync, mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const docs = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const project = resolve(docs, "../Jint.Playground/Jint.Playground.csproj");
const target = join(docs, "public/playground-runtime");
const output = mkdtempSync(join(tmpdir(), "jint-playground-"));

try {
  const publish = spawnSync("dotnet", ["publish", project, "-c", "Release", "-o", output, ...process.argv.slice(2)], { stdio: "inherit" });
  if (publish.status !== 0) {
    process.exit(publish.status ?? 1);
  }

  rmSync(target, { recursive: true, force: true });
  cpSync(join(output, "wwwroot"), target, { recursive: true });
  writeFileSync(join(target, ".gitignore"), "*\n");
  console.log(`Published the playground runtime to ${target}`);
} finally {
  rmSync(output, { recursive: true, force: true });
}
