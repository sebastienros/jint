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
    [TestCase("taker.takeAbstract({})", typeof(MemberAccessException))]
    [TestCase("new Open()", typeof(MemberAccessException))]
    [TestCase("JSON.stringify(writeOnly)", typeof(ArgumentException))]
    [TestCase("Object.keys(foreignEntries)", typeof(TargetException))]
    [TestCase("cells.cells", typeof(TargetParameterCountException))]
#if NET8_0_OR_GREATER
    // The .NET Framework boxes a ref struct.
    [TestCase("new Window()", typeof(TargetException))]
    [TestCase("windows.generic('a')", typeof(NotSupportedException))]
    [TestCase("windows.a", typeof(NotSupportedException))]
    [TestCase("windowOf()", typeof(NotSupportedException))]
#endif
    public void TheHostGetsTheExceptionOfReflection(string script, Type expected)
    {
        script = $"try {{ {script}; }} catch {{ }}";
        Caught.Exception(() => CreateEngine().Execute(script)).Should().BeOfType(expected);

        var asked = 0;
        Caught.Exception(() => CreateEngine(_ => { asked++; return true; }).Execute(script)).Should().BeOfType(expected);
        asked.Should().Be(0);
    }

    /// <summary>The <c>length</c> of a collection is a function, whose exceptions the handler decides about.</summary>
    [TestCase("writeOnlyCount.length", typeof(ArgumentException))]
    [TestCase("Array.prototype.slice.call(writeOnlyCount)", typeof(ArgumentException))]
    [TestCase("indexerCount.length", typeof(TargetParameterCountException))]
    [TestCase("Array.prototype.slice.call(indexerCount)", typeof(TargetParameterCountException))]
    public void TheHostGetsTheExceptionOfReflectionForALengthThatCannotBeRead(string script, Type expected)
    {
        Caught.Exception(() => CreateEngine().Execute(script)).Should().BeOfType(expected);

        Exception? asked = null;
        CreateEngine(e => { asked = e; return true; }).Evaluate($"try {{ {script}; 'done' }} catch (e) {{ e.name }}").AsString().Should().Be("Error");
        asked.Should().BeOfType(expected);
    }

    /// <summary>The activator of the .NET Framework runs it only for the first struct.</summary>
    [Test]
    public void TheConstructorOfAStructRunsForEachStruct()
    {
        CreateEngine().Evaluate("[new Started().value, new Started().value, new Started().value].join()").AsString().Should().Be("9,9,9");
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
        engine.SetValue("Started", typeof(Started));
        engine.SetValue("cells", new CellsHolder());
        engine.SetValue("writeOnlyCount", new WriteOnlyCount());
        engine.SetValue("indexerCount", new IndexerCount());
        engine.SetValue("writeOnly", new WriteOnly());
        // The host says that an object has a type that it does not have.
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
        public void TakeAbstract(Abstract _) { }
    }

    public sealed class WriteOnly
    {
        public int Value { set { } }
    }

    public abstract class Abstract
    {
        public Abstract() { }
    }

    public struct Open<T>
    {
        public Open() => Value = default;
        public T? Value { get; set; }
    }

    public struct Started
    {
        public Started() => Value = 9;
        public int Value { get; }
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
