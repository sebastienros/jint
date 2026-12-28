# The DOM binding contract

`contract.json` is the source of `Jint.Browser/Dom/Generated/*.g.cs`. It lists every interface with its parent and wrapper kind, every member with its C# body and length, every constant, collection accessor and string enum, and every member left out with the reason. `BindingContract` reads it and `Emitter` writes the C#.

An accessor class that overrides `TryGetIndex` is an indexed property getter, so the emitter gives the prototype of its interface `Symbol.iterator`, for a node such as a form as well as for a collection.

To change a binding, change the contract, regenerate, and review the diff of the generated C#. Never edit a `.g.cs` file by hand.

```bash
JINT_DOM_BINDINGS=update dotnet test -c Release --project Jint.Tests.Browser/Jint.Tests.Browser.csproj --filter FullyQualifiedName~DomBindingsStalenessTests
dotnet test -c Release --project Jint.Tests.Browser/Jint.Tests.Browser.csproj --filter FullyQualifiedName~DomBindingsStalenessTests
```

The first command writes the files. The second compares them byte for byte with what the emitter produces, as every test run does. The emitter also runs from the command line, with `--contract tools/dom-bindings/contract.json --output Jint.Browser/Dom/Generated`.

The loader refuses an unknown contract version, an interface, field or member that is listed twice, and a child listed before its parent.
