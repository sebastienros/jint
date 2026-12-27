# Which agents load which instruction file

What each tool loads by itself, checked on 2026-08-23 (Claude Code, Copilot CLI, Copilot in VS Code and Amp on 2026-12-23):

| Agent | Root file it loads | Loads a nested `AGENTS.md`? |
| --- | --- | --- |
| OpenAI Codex | `AGENTS.override.md`, then `AGENTS.md` | No, never below the working directory. Its own prompt tells it to look for a nested file in the folder it works in |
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

## How a file is found

- **The folder.** An `AGENTS.md` governs its folder and the folders below. The root file tells every agent to look there, for the
  tools that do not do it themselves.
- **`CLAUDE.md` beside each `AGENTS.md`**, with the single line `@AGENTS.md`. Claude Code needs it. It holds nothing else, so
  there is no second copy of a rule.
- **The table in the root file** names the files that also govern code outside their folder.
- **`.claude/rules`** says the same for Claude Code, for each path. Such a file names the `AGENTS.md` to read and holds nothing
  else. Write one only for paths outside the folder: the others load the file anyway. The one exception is
  `modern-bcl-polyfills.md`. It states its rule, because it applies to every file of the engine.

Long material that is needed only now and then is a plain Markdown file beside the code, such as
`Jint/Native/Object/host-object-shapes.md` or `Jint.Browser/Layout/box-model.md`. No tool loads it by itself, so the
`AGENTS.md` links to it and says when to read it.

## How long a file may be

Every `AGENTS.md` stays under 12 KiB. The hard limit is higher: Codex reads 32 KiB for the root file and all files on the way to
the working folder together, and drops the rest without a message. The Devin CLI cuts at 32 KiB too, and Devin Desktop
documents 12,000 characters for a rule file. The lower number is for the model: a long file costs attention in every task.

When a file gets too long, first remove what the code or a test says, history, and what another file says. Then move a
procedure into a skill or a named file. Keep what to do, where it applies and a short reason.

`Jint.Tests/AgentInstructionFileTests.cs` checks the size, the links and the `CLAUDE.md` files, and that the root table
names every file that `.claude/rules` names.
