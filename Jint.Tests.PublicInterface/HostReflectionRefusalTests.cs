#nullable enable
using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// Calls that reflection refuses before any code of the host runs. There is no exception of the host then, so the one of
/// reflection reaches the host as it is, and <see cref="Options.InteropOptions.ExceptionHandler"/> is not asked.
/// </summary>
public class HostReflectionRefusalTests
{
    [Theory]
    [InlineData("taker.takeGetOnly({ value: 5 })", typeof(ArgumentException))]
    [InlineData("taker.takeGetOnly({ Value: 5 })", typeof(ArgumentException))]
    [InlineData("taker.takeIndexed({ Item: 'x' })", typeof(TargetParameterCountException))]
    [InlineData("taker.takeIndexed({ item: 'x' })", typeof(TargetParameterCountException))]
    [InlineData("taker.takeAbstract({})", typeof(MissingMethodException))]
    [InlineData("taker.takeAmbiguous({})", typeof(AmbiguousMatchException))]
    [InlineData("new Open()", typeof(ArgumentException))]
    [InlineData("JSON.stringify(writeOnly)", typeof(ArgumentException))]
    [InlineData("Object.keys(foreignEntries)", typeof(TargetException))]
    [InlineData("cells.cells", typeof(TargetParameterCountException))]
    [InlineData("cells.cells = 'x'", typeof(TargetParameterCountException))]
#if NET8_0_OR_GREATER
    // The .NET Framework boxes a ref struct.
    [InlineData("new Window()", typeof(NotSupportedException))]
    [InlineData("windows.generic('a')", typeof(NotSupportedException))]
    [InlineData("windows.a", typeof(NotSupportedException))]
    [InlineData("windowOf()", typeof(NotSupportedException))]
#endif
    public void TheHostGetsTheExceptionOfReflection(string script, Type expected)
    {
        script = $"try {{ {script}; }} catch {{ }}";
        Record.Exception(() => CreateEngine().Execute(script)).Should().BeOfType(expected);

        var asked = 0;
        Record.Exception(() => CreateEngine(_ => { asked++; return true; }).Execute(script)).Should().BeOfType(expected);
        asked.Should().Be(0);
    }

    /// <summary>The <c>length</c> of a collection is a function, whose exceptions the handler decides about.</summary>
    [Theory]
    [InlineData("writeOnlyCount.length", typeof(ArgumentException))]
    [InlineData("Array.prototype.slice.call(writeOnlyCount)", typeof(ArgumentException))]
    [InlineData("indexerCount.length", typeof(TargetParameterCountException))]
    [InlineData("Array.prototype.slice.call(indexerCount)", typeof(TargetParameterCountException))]
    [InlineData("foreignCollection.length", typeof(TargetException))]
    public void TheHostGetsTheExceptionOfReflectionForALengthThatCannotBeRead(string script, Type expected)
    {
        Record.Exception(() => CreateEngine().Execute(script)).Should().BeOfType(expected);

        Exception? asked = null;
        CreateEngine(e => { asked = e; return true; }).Evaluate($"try {{ {script}; 'done' }} catch (e) {{ e.name }}").AsString().Should().Be("Error");
        asked.Should().BeOfType(expected);
    }

    /// <summary>.NET chooses among the constructors that take one argument, and prefers the more special one.</summary>
    [Fact]
    public void ReflectionChoosesTheConstructorThatTakesTheDefaultValues()
    {
        CreateEngine().Evaluate("taker.takeChosen({})").AsString().Should().Be("string");
    }

    private static Engine CreateEngine(Options.ExceptionHandlerDelegate? handler = null)
    {
        var engine = new Engine(options =>
        {
            if (handler is not null)
            {
                options.Interop.ExceptionHandler = handler;
            }
        });
        engine.SetValue("taker", new Taker());
        engine.SetValue("Open", typeof(Open<>));
        engine.SetValue("cells", new CellsHolder());
        engine.SetValue("writeOnlyCount", new WriteOnlyCount());
        engine.SetValue("indexerCount", new IndexerCount());
        engine.SetValue("writeOnly", new WriteOnly());
        // The host says that an object has a type that it does not have.
        engine.SetValue("foreignCollection", ObjectWrapper.Create(engine, new object(), typeof(IReadOnlyCollection<int>)));
        engine.SetValue("foreignEntries", ObjectWrapper.Create(engine, new object(), typeof(IDictionary<string, int>)));
#if NET8_0_OR_GREATER
        engine.SetValue("Window", typeof(Window));
        engine.SetValue("windows", new Windows());
        engine.SetValue("windowOf", new WindowOf(static () => default));
#endif
        return engine;
    }

    public sealed class Taker
    {
        public void TakeGetOnly(GetOnly _) { }
        public void TakeIndexed(Indexed _) { }
        public void TakeAbstract(Abstract _) { }
        public void TakeAmbiguous(Ambiguous _) { }
        public string TakeChosen(Chosen x) => x.By;
    }

    public sealed class GetOnly
    {
        public int Value => 1;
    }

    public sealed class WriteOnly
    {
        public int Value { set { } }
    }

    public sealed class Indexed
    {
        public string this[int index] { get => ""; set { } }
    }

    public abstract class Abstract
    {
        public Abstract() { }
    }

    public sealed class Ambiguous
    {
        public Ambiguous(string? _ = null) { }
        public Ambiguous(Uri? _ = null) { }
    }

    public sealed class Chosen
    {
        public Chosen(object? _ = null) => By = "object";
        public Chosen(string _) => By = "string";
        public string By { get; }
    }

    public struct Open<T>
    {
        public Open() => Value = default;
        public T? Value { get; set; }
    }

    public sealed class CellsHolder
    {
        [IndexerName("Cells")]
        public string this[int index] { get => ""; set { } }
    }

    public abstract class Counted : IReadOnlyCollection<int>
    {
        int IReadOnlyCollection<int>.Count => 0;
        public IEnumerator<int> GetEnumerator() => Enumerable.Empty<int>().GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    public sealed class WriteOnlyCount : Counted
    {
        public int Count { set { } }
    }

    public sealed class IndexerCount : Counted
    {
        [IndexerName("Count")]
        public int this[int index] => index;
    }

#if NET8_0_OR_GREATER
    public ref struct Window
    {
        public Window() => Value = 1;
        public int Value { get; }
    }

    public delegate Window WindowOf();

    public sealed class Windows
    {
        public Window Generic<T>(T _) => default;
        public Window this[string key] => default;
    }
#endif
}
