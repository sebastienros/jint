#nullable enable

namespace Jint.Tests.Runtime;

/// <summary>
/// A built-in constructor that is called without <c>new</c> has the NewTarget <c>undefined</c>, and takes the active function
/// for it, such as in step 2 of https://tc39.es/ecma262/#sec-regexp-pattern-flags. The <c>this</c> value plays no part. Several
/// constructors took it for the new target, so a call through a namespace object gave another result than a plain call
/// (sebastienros/jint#5189). All expected values are Node 26's.
/// </summary>
public class ConstructorCalledAsMethodTests
{
    private static string Evaluate(string expression)
        => new Engine().Evaluate($"String((() => {{ {expression} }})())").AsString();

    [Theory]
    // 4.b: a call returns a RegExp argument itself when its constructor is the new target and there are no flags.
    [InlineData("const word = /[a-z]+/; return RegExp(word) === word;", "true")]
    [InlineData("const word = /[a-z]+/; return lib.RegExp(word) === word;", "true")]
    [InlineData("const word = /[a-z]+/; return RegExp.call(null, word) === word;", "true")]
    [InlineData("const word = /[a-z]+/; return Reflect.apply(RegExp, class {}, [word]) === word;", "true")]
    // Another constructor, flags or new make a copy, also where the pattern's constructor is the this value.
    [InlineData("const word = /a/; word.constructor = Object; return lib.RegExp(word) === word;", "false")]
    [InlineData("const word = /a/; word.constructor = lib; return lib.RegExp(word) === word;", "false")]
    [InlineData("const word = /a/g; const copy = lib.RegExp(word, 'i'); return (copy === word) + ' ' + copy.flags;", "false i")]
    [InlineData("const word = /a/; return new lib.RegExp(word) === word;", "false")]
    public void ACallOfRegExpReturnsItsArgumentWhateverTheReceiver(string script, string expected)
    {
        Evaluate("const lib = { RegExp }; " + script).Should().Be(expected);
    }

    [Theory]
    [InlineData("RegExp")]
    [InlineData("Array")]
    [InlineData("Function")]
    [InlineData("(async () => {}).constructor")]
    [InlineData("(function* () {}).constructor")]
    [InlineData("(async function* () {}).constructor")]
    public void ThePrototypeIsNotTakenFromTheReceiver(string constructor)
    {
        // Once with a receiver that is no constructor, and once with one that is.
        Evaluate($$"""
            const C = {{constructor}};
            const results = [];
            for (const receiver of [{}, function () {}]) {
              receiver.prototype = { version: 1 };
              const made = C.call(receiver);
              results.push(Object.getPrototypeOf(made) === C.prototype, made.version);
            }
            return JSON.stringify(results);
            """).Should().Be("[true,null,true,null]");
    }

    [Fact]
    public void ACallOfDateReadsNothingFromTheReceiver()
    {
        Evaluate("""
            const lib = { Date, get prototype() { throw new Error('read'); } };
            return typeof lib.Date();
            """).Should().Be("string");
    }

    [Theory]
    // https://tc39.es/ecma262/#sec-finalization-registry-cleanup-callback, step 1: only new makes a registry.
    [InlineData("FinalizationRegistry(() => {})")]
    [InlineData("lib.FinalizationRegistry(() => {})")]
    [InlineData("FinalizationRegistry.call(class {}, () => {})")]
    public void FinalizationRegistryRequiresNew(string call)
    {
        Evaluate($$"""
            const lib = { FinalizationRegistry };
            try { {{call}}; return 'no throw'; } catch (e) { return e.constructor === TypeError; }
            """).Should().Be("true");
    }
}
