---
title: Thread safety
description: What can be shared between threads, and what cannot.
---
:::danger[Jint does not notice a second thread]
An `Engine` is for one thread at a time. Version 4.18 does not check this: a second call runs at the same moment and can corrupt data, mix up requests or hang. No exception tells you.
:::

| Object | Share it between threads and engines? |
|---|---|
| `Engine` | No. One operation at a time |
| `Prepared<Script>`, `Prepared<Module>` | Yes |
| `Options` | Yes, after you have finished setting it up |
| `Constraint` object | No. [Pass a function](constraints.md#write-your-own-limit) that creates one for each engine |
| JavaScript object, array or function | No. It belongs to its engine |
| `TypeResolver` | Yes |

## Use an engine in a server

- Create an engine for each request, or take one from a pool and give it back when the request is finished.
- Do not register an `Engine` as a singleton.
- With `EvaluateAsync` and the other `…Async` methods, the engine is busy **until the task has completed**. Await it before you return or dispose the engine.
- After an `await`, the script can continue on another thread. This is fine, because only one thread runs it at a time.

## Call back from another thread

A JavaScript function that your code keeps still belongs to its engine. Do not call it from a timer or an event on another thread. Put the call into a queue and run it on the thread that uses the engine.

A delegate that returns a `Task` needs no queue. The task can finish on any thread, and the engine continues the script itself.

## Do not change options later

Finish an `Options` object before you create an engine from it. A later change has no error: some settings change the running engine, and others are ignored.
