#nullable enable

using Acornima;
using Jint.Native;
using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The buffer boundary assertions <c>\A</c>, <c>\z</c> and <c>\Z</c>
/// (https://github.com/tc39/proposal-regexp-buffer-boundaries). test262's <c>built-ins/RegExp/buffer-boundaries</c>
/// covers what they match; these cover how they combine with the rest of a pattern, the string methods that search with
/// them, and the errors Jint reports for a pattern that uses them.
/// </summary>
public class RegExpBufferBoundaryTests
{
    private static JsValue Evaluate(string source) => new Engine().Evaluate(source);

    [TestCase(@"/(?m:\Ax|^y)/u.exec('a\ny').index", 2)]
    [TestCase(@"/(?m:x\z|y$)/u.exec('y\nx\nx').index", 0)]
    [TestCase(@"/(?m:x\z)/u.exec('x\nx').index", 2)]
    [TestCase(@"/\A(?:a|b)+\z/v.exec('abba')[0].length", 4)]
    [TestCase(@"/(\A)(x)(\Z)/u.exec('x\n').length", 4)]
    [TestCase(@"/\w+\Z/iu.exec('one two\r\n').index", 4)]
    public void CombineWithTheRestOfAPattern(string script, int expected)
    {
        Evaluate(script).AsNumber().Should().Be(expected);
    }

    [TestCase(@"'a\nb\n'.replace(/^/gmu, '>')", ">a\n>b\n>")]
    [TestCase(@"'a\nb\n'.replace(/\A/gmu, '>')", ">a\nb\n")]
    [TestCase(@"'a\nb\n'.replace(/\z/gmu, '<')", "a\nb\n<")]
    [TestCase(@"'a\nb\n'.replace(/\Z/gmu, '<')", "a\nb<\n<")]
    [TestCase(@"'a b\n'.split(/\s*\Z/u).join('|')", "a b|")]
    [TestCase(@"[...'a\r\n'.matchAll(/\Z/gu)].map(m => m.index).join()", "1,2,3")]
    public void AreFoundByTheStringMethods(string script, string expected)
    {
        Evaluate(script).AsString().Should().Be(expected);
    }

    [TestCase(@"/^\\A$/u.test('\\A')")]
    [TestCase(@"/^\\\\z$/u.test('\\\\z')")]
    [TestCase(@"/^\A\\A\z$/u.test('\\A')")]
    [TestCase(@"/^\cA$/u.test('\x01')")]
    [TestCase(@"/^\A\z\Z$/.test('AzZ')")]
    [TestCase(@"/^[\A\z\Z]+$/.test('ZAz')")]
    public void LeaveTheOtherReadingsOfTheirLettersAlone(string script)
    {
        Evaluate(script).AsBoolean().Should().BeTrue();
    }

    [Test]
    public void WorkInAPreparedScriptSharedByEngines()
    {
        var script = Engine.PrepareScript(@"/\Ab\Z/mu.test(input)");

        new Engine().SetValue("input", "b\n").Evaluate(script).AsBoolean().Should().BeTrue();
        new Engine().SetValue("input", "a\nb\n").Evaluate(script).AsBoolean().Should().BeFalse();
    }

    // \B has the same grammar as the new assertions, so whatever is wrong with a pattern is reported for both alike.
    [TestCase(@"\A*", "u")]
    [TestCase(@"\z{2,1}", "u")]
    [TestCase(@"[\A]", "u")]
    [TestCase(@"[\q{\Z}]", "v")]
    [TestCase(@"(\Z", "v")]
    [TestCase(@"\A)", "u")]
    [TestCase(@"\Aa{2,1}", "u")]
    [TestCase(@"\A\-", "u")]
    [TestCase(@"{0}\A", "u")]
    [TestCase(@"\A", "uv")]
    [TestCase(@"\A", "ux")]
    public void ReportAnInvalidPatternAsWordBoundariesDo(string pattern, string flags)
    {
        var wordBoundary = pattern.Replace(@"\A", @"\B").Replace(@"\z", @"\B").Replace(@"\Z", @"\B");

        var literal = LiteralError(pattern, flags);
        var expected = LiteralError(wordBoundary, flags);
        literal.Index.Should().Be(expected.Index);
        literal.Code.Should().Be(expected.Code);
        literal.Description.Should().Be(expected.Description.Replace(wordBoundary, pattern));

        ConstructorError(pattern, flags).Should().Be(ConstructorError(wordBoundary, flags).Replace(wordBoundary, pattern));
    }

    private static ParseError LiteralError(string pattern, string flags)
    {
        var exception = Caught.Exception(() => Engine.PrepareScript($"var x;\n  x = /{pattern}/{flags};"));
        return exception.Should().BeOfType<ScriptPreparationException>().Which
            .InnerException.Should().BeAssignableTo<ParseErrorException>().Which.Error;
    }

    private static string ConstructorError(string pattern, string flags)
    {
        var engine = new Engine().SetValue("pattern", pattern).SetValue("flags", flags);
        return engine.Evaluate("try { new RegExp(pattern, flags); 'no error'; } catch (e) { e.name + ': ' + e.message; }").AsString();
    }
}
