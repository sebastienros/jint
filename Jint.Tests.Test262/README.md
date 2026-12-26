To generate test suite, run:

```
dotnet tool restore
dotnet test262 generate
```

## Languages and time zones

The suite asks for other languages than English and for exact time zones, so each engine calls
`options.UseLocalization()` of the package `Jint.Localization`, as a host does. The main
[README](../README.md#other-languages-and-exact-time-zones) says what the package brings.
