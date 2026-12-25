---
title: Jint 4.x
description: The stable version of Jint, 4.18.
---
Jint 4.18 is the stable version. It runs on .NET Framework 4.6.2 and later, .NET Standard 2.0 and 2.1, .NET 8 and .NET 10.

```bash
dotnet add package Jint
```

```csharp
var engine = new Engine()
    .SetValue("log", new Action<object>(Console.WriteLine));

engine.Execute("log('Hello from JavaScript')");
```

:::note[Only a trial]
These pages are the README of the `4.x` branch, cut by a script to show the version picker. Their text is not final.
:::
