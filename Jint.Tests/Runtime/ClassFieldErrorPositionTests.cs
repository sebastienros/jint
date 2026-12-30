#nullable enable

using Jint.Runtime;

namespace Jint.Tests.Runtime;

/// <summary>
/// The error of a class field that cannot be defined is where the field is: at its initializer, or at its key when it has
/// none. The positions are those of Node.js 26, except that a call is at its start and not at what it calls.
/// </summary>
public class ClassFieldErrorPositionTests
{
    /// <summary>A parent with a default constructor, whose object already has a <c>y</c> that nothing can redefine.</summary>
    private const string Fixed = "class A { x = Object.defineProperty(this, 'y', { value: 1 }); }\n";

    /// <summary>A parent that returns the object it is given, so a private field can be added twice.</summary>
    private const string Returning = "class A { constructor(o) { return o; } }\n";

    private const string Twice = "\nnew B(new B({}));";

    private const string Constructor = "\n  constructor(o) {\n    super(o);\n  }";

    [Theory]
    [InlineData(Fixed + "class B extends A {\n  z = 1;\n  y;\n}\nnew B(1);", 4, 3)]
    [InlineData(Fixed + "class B extends A {\n  y;" + Constructor + "\n}\nnew B(1);", 3, 3)]
    [InlineData(Fixed + "class B extends A {\n  y = 5;\n}\nnew B(1);", 3, 7)]
    [InlineData(Fixed + "class B extends A {\n  y = 5;" + Constructor + "\n}\nnew B(1);", 3, 7)]
    [InlineData(Fixed + "class B extends A {\n  y = [1].map(x => x);\n}\nnew B(1);", 3, 7)]
    [InlineData(Fixed + "class B extends A {\n  y = [1]?.map(x => x);\n}\nnew B(1);", 3, 7)]
    [InlineData(Fixed + "class B extends A {\n  ['y'];\n}\nnew B(1);", 3, 4)]
    [InlineData(Fixed + "class B extends A {\n  ['y'];" + Constructor + "\n}\nnew B(1);", 3, 4)]
    [InlineData(Returning + "class B extends A {\n  #y;\n}" + Twice, 3, 3)]
    [InlineData(Returning + "class B extends A {\n  #y;" + Constructor + "\n}" + Twice, 3, 3)]
    [InlineData(Returning + "class B extends A {\n  #y = 1;\n}" + Twice, 3, 8)]
    [InlineData("class B {\n  x = Object.freeze(this);\n}\nnew B(1);", 2, 7)]
    [InlineData("class B {\n  static x = Object.freeze(this);\n}", 2, 14)]
    public void TheErrorIsAtTheField(string script, int line, int column)
    {
        foreach (var configure in new Action<Options>[] { _ => { }, options => options.Debugger.Enabled = true })
        {
            var engine = new Engine(configure);

            var error = Invoking(() => engine.Execute(script, "s.js")).Should().ThrowExactly<JavaScriptException>().Which;

            error.Error.Get("name").AsString().Should().Be("TypeError");
            error.Location.SourceFile.Should().Be("s.js");
            error.Location.Start.Line.Should().Be(line);
            error.JavaScriptStackTrace!.Split('\n')[0].TrimEnd('\r', ')').Should().EndWith($"s.js:{line}:{column}");
        }
    }
}
