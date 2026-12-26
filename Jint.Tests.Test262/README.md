To generate test suite, run:

```
dotnet tool restore
dotnet test262 generate
```

## Reusable provider examples

`NodaTimeZoneProvider.cs` and `MeziantouCldrProvider.cs` in this directory are not just test
fixtures — they are working examples of the provider extension points described in the
main [README](../README.md#extending-temporal-and-intl-with-custom-providers). The test
suite reaches its current test262 conformance numbers by registering them on the
`Engine.Options.Temporal.TimeZoneProvider` and `Engine.Options.Intl.CldrProvider`
properties; end users can copy these files into their own projects, with the NuGet packages
the main README names, to get the same behaviour. `Jint.Tests.PublicInterface` compiles both
files too, so they use nothing but Jint's public API.

`MeziantouCldrProvider.cs` fills lists, relative times, units and the default digits of a
locale, and needs .NET 10 or later. For an older .NET, see the
[ICU4N sample of Jint 4.19.0](https://github.com/sebastienros/jint/blob/v4.19.0/Jint.Tests.Test262/IcuCldrProvider.cs).
