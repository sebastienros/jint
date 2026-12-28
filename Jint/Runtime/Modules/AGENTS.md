# Agent instructions: modules

Governs `Jint/Runtime/Modules/` and `Jint/Engine.Modules.cs`. How a host uses modules is in
[the guide](../../../docs/_content/guide/modules.md).

### When a load fails

- **A failure that bounds execution does not become a rejection.** Ask `ModuleLoadCompletion.MustPropagateLoaderException`, and do not
  catch more widely. Otherwise a limit turns into a failed `import()` that the script ignores.
- **Where the other failures go depends on the loader.** Hosts rely on each row:

  | The loader | A failure |
  | --- | --- |
  | synchronous, throws `JavaScriptException` | rejects the promise |
  | synchronous, throws anything else | reaches the caller of `Modules.Import` or of the script's `import()`; rejects the promise of `StartImport` and `ImportAsync`, and inside an event-loop job, which has no caller |
  | asynchronous | rejects the promise |

- **Linking throws when the native stack is short; evaluation returns a throw completion.** Keep that difference: an exception out of
  evaluation counts as an interruption, and script could not catch it.
- **A module that an exception interrupts is evaluated and keeps its error**, as after a `throw`, and so does every module that waits
  for it. The exception still reaches the host. Within the cycle nothing runs it again, because modules of its graph can still be
  suspended. New code that runs for a module after `Evaluate()` returned reports such an exception to `EndInterruptedEvaluation`.
  Otherwise the next import waits for `PromiseTimeout`.
- **Once its cycle has ended, a module that did not finish by itself starts over at the next import**, in the same record: one that was
  suspended, or that an exception interrupted. An error would stay for the life of the engine, because nothing leaves the registry. So
  read `CyclicModuleRecord.Status`, never its field, and keep what a second `InitializeEnvironment` needs.
- **Only the load phase is a loop.** Linking and evaluation recurse once per module, so how deep a graph can be imported depends on the
  stack of the thread. A test of a very deep graph asserts `LoadRequestedModules`, or brings a thread with enough stack.

### Threads and time

- **The three host entries differ in who runs the engine:**

  | Entry | Who runs it |
  | --- | --- |
  | `Modules.Import` | the calling thread, which blocks; it deadlocks when the loader needs that same thread |
  | `Modules.ImportAsync` | the thread that resumes the `await` |
  | `Modules.StartImport` | the host, by calling `engine.Tasks.ProcessTasks()` |

- **A load that ends inside the loader call continues on that stack; one that ends later is queued.** A failure that bounds execution
  then comes out of the import call or out of the pump. A test chooses which one it means, as the pair in `AsyncModuleLoaderTests`
  does; otherwise the load of the machine decides.
- **A completion touches the engine only through the event loop**, with the generation from when the load was registered. It enters the
  realm that asked before it loads the next module, because a browser frame has a module map of its own (`Realm.ModuleLoader`).
- **The engine may ask a loader to resolve the same pair twice.** Do not count `Resolve` calls as imports.

### Names, options and paths

- **Name a module only with `ModuleFactory.LocationOf`.** Its own imports resolve against that name, and so do its stack traces.
- **A module that a host loader supplies gets `Engine.DefaultModuleParsingOptions`** unless the loader names others, on the synchronous
  and the asynchronous path.
- **`NodeStyleModuleLoader` checks the path that it opens, after decoding.** Build its uri with `CreateResolvedFile`, not with
  `new Uri(path)`, which decodes a second time and can leave the base path. The check does not resolve links.
- **`NodeStyleModuleLoader` returns a bare name that it cannot find as `SpecifierType.Bare`** instead of failing, so that modules added
  with `Engine.Modules.Add` still resolve.
