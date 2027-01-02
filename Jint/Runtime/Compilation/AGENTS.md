# Agent instructions: compiled code

Governs `Jint/Runtime/Compilation/`: the compiler behind `Options.Compilation`, which is off by default. How it works, and what
exists twice and why, is in [the design page](../../../docs/design/compiled-code.md). Keep that page in step with the code.

### One implementation

- **Compiled code calls what the interpreter calls.** An operator is a static method of its handler, on evaluated operands and with
  the node that errors are reported at. Need something that a handler does inside itself? Move it into such a method first, in a pull
  request of its own, with the handler calling it.
- **Only two things may be there twice:** the order of statements and jumps, and arithmetic or a comparison of two raw numbers.
- **What has no code of its own and touches no variable of the function runs through its handler** (`CompiledCodeState.Interpret`).
  What does touch one keeps the whole function with the interpreter. Do not go back to the interpreter in the middle of a function.

### Nothing may differ

- **Results, errors, their places, stack traces and the statement count** are those of the interpreter. Add each new form to
  `CompiledFunctionTests`, which compares both for many operands. Then run the suites with `JINT_COMPILATION=always`.
- **Each statement is counted where `JintStatementList` and the handlers count it.** When you change a count there, change
  `ExpressionTreeWriter.WriteStatement` too.
- **Wrap each call that can throw in `Throwing`.** It notes the statement for an error that has no place of its own. What ran last in
  the engine does not say it: that can be a callback that has returned.
- **Operands are evaluated from left to right, once.** A pure calculation is written where it is used, so copy it
  (`Simplify`) before a second use, and copy the left operand when the right one assigns a variable of the function (`Operands`).

### Engines share the code

- **Nothing of an engine goes into `CompiledCode` or a constant of the tree:** no handler, cache, object or function. It goes into
  `CompiledCodeState`, which each engine makes for itself.
- **Engines can reach `SharedRunCount` at the same time.** Whichever write wins has to do.

### Speed

- **Pass nothing by reference except the two variables made for it** (`_result`, `_converted`). A variable whose address is taken
  lives in memory and not in a register.
- **An engine with the option off pays one null test per call.** Keep it so.

### Trimming

- **Only the setter of `CompilationOptions.Enabled` names the compiler**, so trimming removes it from a host that never turns it on.
- **That setter asks `DynamicCode.CanCompile` in the same `if`**, so a Native AOT build drops the compiler even when the host turns it
  on. The build looks at one method at a time: a check further in would keep it.
- `Jint.TrimmedExample` checks both, the second when it is published with `DynamicCodeSupport=false`.
