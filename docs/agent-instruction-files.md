# Which agents load which instruction file

The root `AGENTS.md` keeps itself under 24 KiB and every co-located `AGENTS.md` under 32 KiB, and
`Jint.Tests/AgentInstructionFileTests.cs` fails the build when either is crossed. This page holds the evidence
those two numbers rest on, verified 2026-08-23 (the Claude Code, Copilot CLI, Copilot in VS Code and Amp rows
2026-12-23), so the root file does not have to carry it.

| Agent | Root file it loads | Loads a nested `AGENTS.md`? |
| --- | --- | --- |
| OpenAI Codex | `AGENTS.override.md`, then `AGENTS.md` | No — never below the working directory |
| Claude Code | `CLAUDE.md`, which imports `AGENTS.md`; it reads `AGENTS.md` itself only where no `CLAUDE.md` is found in the working directory or above it | Yes — opening a file loads the `CLAUDE.md` of its directory and of each directory above it, and each of those imports the `AGENTS.md` beside it; a `.claude/rules/*.md` whose `paths:` match loads at the same moment |
| Copilot cloud agent | `AGENTS.md` (since 2025-08-28) *and* `.github/copilot-instructions.md`; both are supplied | Yes, `**/AGENTS.md`, nearest in the tree wins |
| Copilot code review | `AGENTS.md` (since 2026-06-18) | No — root only |
| Copilot CLI | `AGENTS.md`, `CLAUDE.md`, `.github/copilot-instructions.md` | Yes — from the directories on the path of a file it works on |
| Copilot in VS Code | `AGENTS.md` | Yes in the Copilot harness. The older Local harness, to be removed by February 2027, has it off by default and then injects the *path*, not the content; it reads `.claude/rules/*.md` |
| Copilot in Visual Studio / JetBrains | `.github/copilot-instructions.md` only — no `AGENTS.md` support | No |
| Cursor | `AGENTS.md`, `CLAUDE.md`, `.cursor/rules/*.mdc` | Yes, combined with parents, more specific wins |
| Amp | `AGENTS.md`, falling back per directory to `AGENT.md` / `CLAUDE.md`; `.claude/rules/*.md` | Yes, lazily, when it reads a file in that subtree |
| Devin Desktop (ex-Windsurf) / Devin CLI | `AGENTS.md`, `.devin/rules/*.md`, `.windsurf/rules/*.md` | Yes — a subdirectory file becomes a glob rule for `<dir>/**` |
| Gemini CLI | `GEMINI.md`; `AGENTS.md` only if `context.fileName` names it | Upward from a touched path, just in time |
| Jules | `AGENTS.md` at the repository root | Not documented |
| Aider | nothing automatically; needs `read: [AGENTS.md]` in `.aider.conf.yml` | No |

A one-line `CLAUDE.md` — the single import `@AGENTS.md` — sits beside every co-located `AGENTS.md`, mirroring
the repository root. It is Claude Code's route into a nested file, and `AgentInstructionFileTests` fails when one
is missing or holds anything else: the substance is in the `AGENTS.md`, and a `CLAUDE.md` that grew any would be
a second copy nothing holds to the first. An agent that descends by itself and reads both names simply arrives
at the same file by a second path; nothing is duplicated either way, because the pointer is an import rather
than a copy.

A `.claude/rules` file adds a route where that one does not reach: a test project, or a partial class in another
directory, governed by an `AGENTS.md` that is not above it. Write one only for such paths, because a rule whose
`paths:` stay inside the directory of its `AGENTS.md` repeats a load that already happens. Amp and VS Code's Local
harness read these files too, and neither needs more of them: Amp descends by itself, and the Local harness has
the root index. Each rule says from where its file does not load, and never asks for a file that is already
loaded to be read again, because that puts a second full copy in the context. Keep the substance out of all of
them.

A recipe too long to sit in the `AGENTS.md` that governs it moves instead to a plain markdown file beside
the same code — `Jint/Native/Object/host-object-shapes.md` was the first, and `Jint/WebApi/Events/event-dispatch.md`
and `Jint.Browser/Layout/box-model.md` followed it — and is reached only by a pointer from that `AGENTS.md`,
and from the root index row when that row named the material. No agent
loads such a file on its own, which is the point: what an agent breaks *before* it knows which file to open
has to stay in the file it loads, while the recipe for what to do instead is only actionable once that area
is open anyway. `AgentInstructionFileTests` does not weigh these files — nothing truncates a document no
agent loads — but every pointer into one, from a file it does weigh, still has to resolve.

Where a document beside that code already exists, the recipe extends it rather than starting a second one.
The field reference for every list in `tools/dom-bindings/overrides.json` lives in the generator's own
`tools/dom-bindings/README.md`, which already described the file in outline, so the binding surface has one
description instead of two; `Jint.Browser/Dom/divergences.md` is the same shape from the other direction —
a register of data beside the code, pointed at from the `AGENTS.md` that governs it.

**32 KiB is Codex's `project_doc_max_bytes` default**, and it is a running budget across the whole
root-to-cwd chain rather than a per-file allowance, so a fat root file starves a nested one; overflow is a
silent mid-file byte truncation whose only signal is a log line below the level `codex exec` prints at. The
Devin CLI caps an always-on rule file at the same 32 KiB, truncating with a pointer to the source. Devin
Desktop documents 12,000 characters per workspace rule file; whether that applies to an `AGENTS.md` its rules
engine processes is undocumented, so treat it as the tightest plausible budget. Claude Code gives only the start
of a file it loads on demand past 40,000 characters in a 200K context window, which 32 KiB stays under.

## What to cut when a file has to shrink

**When the root file is the one, the cut is a trap/remedy split, not a trim.** A gotcha states what an agent
breaks before it knows which file to open; the recipe for what to do instead is only actionable once that file is
open, so it belongs there with a pointer back. That is how the constraints gotcha in the root file was split, and
it is the first thing to try before anything is shortened or the caps are touched — raising a cap makes Codex's
truncation worse, not better. The index keeps its trigger column for the same reason: for a tool that never
descends, the row is the only thing that says when to open a file.

## What makes the budget fail rather than merely be stated

`Jint.Tests/AgentInstructionFileTests.cs` is what makes those numbers fail rather than merely be stated,
since the truncation is silent and nobody was measuring by hand. It counts CRLF line endings — the largest
a checkout can be — reports *every* file's headroom when one crosses, because that is the moment you need
to know where there is room, and holds the routing map together: the root index, the one-line `CLAUDE.md` beside
each file, links and anchors. An agent whose row above does not say that it loads a nested file, Codex among them,
arrives only because the root index names it, and a relocated rule nothing points at is the same outcome as
truncation.

## Native parser routing and documentation

The root index and `.claude/rules/html-parser.md` route parser changes to
[Jint.HtmlParser/AGENTS.md](../Jint.HtmlParser/AGENTS.md), with the one-line `CLAUDE.md` beside it.
Its [contributor guide](../Jint.HtmlParser/CONTRIBUTING.md) holds regeneration, corpus and package-check
recipes outside the instruction budget. The [NuGet README](../Jint.HtmlParser/README.md) holds embedding
usage, defaults, provisional API/version policy and supported threading. `AgentInstructionFileTests`
discovers the new instruction file and checks its budget, routing, links and anchors automatically.
