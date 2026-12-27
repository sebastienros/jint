# Agent instructions: writing for the older target frameworks

Applies to all of `Jint/`, which also builds for `net472`, `netstandard2.0` and `netstandard2.1`.

- **Write the call as on .NET 10 and add the missing API to `Jint/Extensions/Polyfills.cs`**, instead of `#if` in an algorithm. The
  code then still reads like the specification, and dropping a framework means deleting one block.
- **A polyfill has the exact signature of the BCL, without extra defaults.** An extra default changes which overload the newer
  frameworks bind.
- **It lives in an `internal` container, one per receiver type for static members.** Two in one class collide, because the receiver is
  not part of the signature.
- **Check what the old framework does, not only what it offers.** `OrderBy` on .NET Framework may never end with an inconsistent
  comparer, which JavaScript allows. Use `SortExtensions.StableOrder`.
- **Do not give script text to a BCL parser or to `char.IsWhiteSpace`.** Their answers are not JavaScript's and differ between
  frameworks. Use `NumberParser` and `Character.IsJsWhiteSpace`; JSON has its own, smaller set.
- **If you do call `int.TryParse` or a relative, check the last character first.** It accepts trailing NULs in every style.
- **Bound an exact number by its digit count before you build it**, or a long string becomes a large allocation.
