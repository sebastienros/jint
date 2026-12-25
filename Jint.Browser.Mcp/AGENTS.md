# The Model Context Protocol server

Governs `Jint.Browser.Mcp/`, the `mcp` command and `Jint.Tests.Browser/Mcp/`.

- **This project gets no friend access to `Jint.Browser`**, for the reason in
  [the tool's file](../Jint.Browser.Tool/AGENTS.md). `BrowserAgent` calls `Page` members and shapes the answer.
- **Give every tool a `[Description]`.** A model knows nothing else about it: say what the tool does, what it takes, and what
  to call before or after. XML comments do not arrive there, and nothing warns you.
- The description of `snapshot` says that there are no screenshots. Otherwise a model keeps asking for one.
- **A tool answers. It does not throw.** Run it through `AnswerAsync`, and throw `BrowserToolException` with a sentence the
  model can act on. The SDK hides the message of other exceptions.
- A target that matches nothing is an answer (`done: false`, with a hint), not an error. An error is what the model cannot
  repair by looking again.
- **`upload` is the only tool that sends the user's files to a site, and a page can try to instruct the model.** Keep all
  three checks: no upload unless `UploadDirectory` is set; test that the path is inside before you test that it exists;
  resolve every link on the path, a folder as well as the file, and test again. Set no default directory.
- One `Browser` and one `BrowserAgent` serve one client, over standard input and output. Over HTTP every caller would share
  them, so do not add `ModelContextProtocol.AspNetCore`. A host that wants HTTP configures its own sessions.
- `BrowserAgent` runs one tool at a time, so that a snapshot cannot describe a document that a click is replacing.
- Serialize each result through `ToolJsonContext`. Add new types there. Reflection works in a test and fails in the
  published program. `evaluate` is the exception: the page has serialized its answer.
- Test through the client, as `McpFixture` does. A test that calls `BrowserAgent` directly passes with a broken schema.
