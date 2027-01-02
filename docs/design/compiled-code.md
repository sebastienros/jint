# Compiled code

`Options.Compilation.Enabled` lets an engine compile functions that run often to .NET code. It is off by default and a preview
(`JINT0002`). This page says how it works, what it covers, and which parts of the interpreter exist a second time.

## From a call to compiled code

1. `ScriptFunction.CallCore` asks the `ScriptCompiler` of the engine for the code of the function. An engine without the option
   has no compiler, which is the whole cost of the feature when it is off.
2. Until there is code, `RunCounter` counts the calls in the engine, and passes them to the `SharedRunCount` on the syntax tree after
   1, 2, 4 and so on up to 64 calls. All engines that run the same prepared script count together. 200 calls are enough.
3. `CompilationAnalysis` reads the function once. It decides whether the function can be compiled and what kind of value each variable
   has.
4. `ExpressionTreeWriter` writes an expression tree (`System.Linq.Expressions`), and .NET compiles it. That works on every target
   framework. Where .NET would only interpret the result, as under Native AOT, nothing is compiled: the setter of `Enabled` asks
   `DynamicCode.CanCompile`, so a Native AOT build also drops the compiler.
5. The result, a `CompiledCode`, stays on the syntax tree for all engines. Each engine makes a `CompiledCodeState` for it, with
   the handlers of its own that the code uses.

Compiled code is a body like the two that the interpreter has: the checks of the stack, the frame, the execution context and the place
of an error stay with `CallCore`. It has no environment of its own, because its variables are variables of .NET.

An error that does not say where it was raised is located at the statement that runs. The code writes that statement to a parameter of
`CallCore` before each call that can throw (`Throwing`). A calculation with raw numbers cannot, so it writes nothing. The current node of
the engine follows the statements as well (`Note`), except for calculations in a loop.

The memory limit of an engine does not count what steps 2 to 5 allocate (`CountCalls`).

## Kinds of values

| Kind | In the code |
| --- | --- |
| `Number` | a `double` |
| `Boolean` | a `bool`, for an expression only |
| `Value` | a `JsValue` |
| `NumberOrValue` | a `JsValue` that is null for a number, and then a `double` |

A variable has one kind for its whole life. The kind follows from everything that the source assigns to it, so it is never a guess, and
compiled code never has to go back to the interpreter.

## What is compiled

A function with up to four plain parameters and the variables that it declares, built from:

- all operators on them except `in`, `instanceof`, `delete` and `void`, with assignments, updates and `typeof`
- `if`, `for`, `while`, `do`, blocks, `break`, `continue` and `return`, without labels

An expression that touches no variable of the function can be anything: a call, a property, a calculation with outer variables. One
ordinary handler evaluates the whole of it, and gives a number as a `double` where an operator of the compiled code uses it.

Everything else stays with the interpreter: a function with a closure over its variables, a property or a call with one of its
variables, `this`, `arguments`, `eval`, `try`, `switch`, patterns, generators, async functions and constructors. So does all code of an
engine with the debugger, code coverage or operator overloading.

A function that may build a string in a loop stays there too. The interpreter extends the string in place for `s += t`, and compiled code
would make a new object each time. The source does not tell what a variable will hold, so this covers each loop that adds to a variable
to which nothing assigns a number for certain (`CanHoldString`).

## What exists twice

The operators are static methods of their handlers, which both call. These parts have a second version in `ExpressionTreeWriter`:

| Part | Why |
| --- | --- |
| The order of statements, loops and jumps | It is what the compiled code consists of |
| Which statements are counted | Each count is a call in the code. `CompiledFunctionTests` compares the numbers |
| The checks before the body (`CheckBody`) | The interpreter makes them for a body of statements where it makes those of every list, in `JintStatementList` |
| `+ - * / %`, the bitwise operators, `-`, `~` and the comparisons of two raw numbers | One instruction each, or for `%` and the bitwise operators the same static method on two `double`s |
| `++` and `--` of a raw number | One instruction |
| `&&`, `\|\|`, `??`, `!` and `?:` | They are jumps |

One operator has two methods in the interpreter: `+=` makes a string that it can extend later, and `+` does not. Compiled code calls
that of `+` for both. The text is the same.

## What a host can see

Results, error messages, the places of errors, stack traces and limits are the same. These things are not:

- A time limit includes the time that compiling takes. It is longest for the first function of a process, when .NET
  loads and compiles its own compiler. Another thread could compile, which is a later step.
- A string that grows too long in an operator is reported at the operator. The interpreter reports it for `+=` and for a chain of `+`
  at the place it noted last.
- When a built-in throws after its callback has returned, the error still points into the callback. The interpreter leaves it at the
  last statement or at a variable read in it, and compiled code always at the statement.
- With debug mode off, code that a host evaluates through the debugger inside a compiled function does not see the variables of that
  function.
- A profile that takes samples reads the last place that the interpreter noted. Compiled code notes none for a calculation with raw
  numbers, so its time goes to the line of the last call before it.

The remarks of `Options.Compilation.Enabled` tell a host the same.

## Testing

- `CompiledFunctionTests` runs each form in both ways, for many operands, and compares everything above.
- `JINT_COMPILATION=always` runs a whole test project with each function compiled at its first call (`CompilationSwitch`), and
  `JINT_COMPILATION=hot` with the usual threshold. `JINT_COMPILED_FUNCTIONS` is the number of functions that have to be
  compiled, or the run fails. Pull requests run the first in a job of its own.
