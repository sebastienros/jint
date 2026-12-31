using System.Runtime.CompilerServices;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

public class DelegateWrapperTests
{
    [Test]
    public void ShouldSpreadParameters()
    {
        var engine = new Engine();
        engine.SetValue("registerCallback", new DelegateWrapper(engine, new RegisterCallbackDelegate(RegisterCallback)));

        engine.Execute(@"
                var argsConcat = '';
                registerCallback((valTest, valOther, valNumber) => {
                    argsConcat+=typeof valTest;
                    argsConcat+=' ' + typeof valOther;
                    argsConcat+=' ' + typeof valNumber;
                }, 'test', 'other', 1337);
            ");

        engine.Evaluate("argsConcat == 'string string number'").AsBoolean().Should().BeTrue();
    }

    /// <summary>
    /// A publication without reflection has no conversions, whatever the script passes: the host is told which switch
    /// that is, as docs/_content/reference/native-aot.md says, and the script gets no TypeError to catch.
    /// </summary>
    [Test]
    public void AReflectionFreePublicationNamesItsSwitch()
    {
        var engine = new Engine(options => options.SetTypeConverter(_ => new ReflectionFreeTypeConverter()));
        engine.SetValue("f", new Func<int, int>(x => x));

        engine.Evaluate("f(1)").AsNumber().Should().Be(1);
        Invoking(() => engine.Evaluate("try { f(1.5) } catch { }"))
            .Should().Throw<NotSupportedException>().WithMessage(NativeHostInterop.ConversionMessage);
    }

    /// <summary>
    /// Every compiled expression and every script function that converts to a delegate has a method of its own, so a cache
    /// that keeps them grows with every script a host runs.
    /// </summary>
    [Test]
    public void AMethodCompiledAtRunTimeIsNotKeptAlive()
    {
        var methods = DescribeCompiledDelegates();

        for (var i = 0; i < 3; i++)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true);
            GC.WaitForPendingFinalizers();
        }

        methods.Count(static x => x.IsAlive).Should().Be(0);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<WeakReference> DescribeCompiledDelegates()
    {
        var methods = new List<WeakReference>();
        for (var i = 0; i < 10; i++)
        {
            var value = System.Linq.Expressions.Expression.Parameter(typeof(int));
            var compiled = System.Linq.Expressions.Expression.Lambda<Func<int, int>>(value, value).Compile();
            DelegateMetadata.For(compiled).Parameters.Should().ContainSingle().Which.ParameterType.Should().Be(typeof(int));
            methods.Add(new WeakReference(compiled.Method));
        }

        return methods;
    }

    private static void RegisterCallback(CallbackAction callback, params object[] arguments)
    {
        callback.Invoke(arguments);
    }

    private delegate void RegisterCallbackDelegate(CallbackAction callback, params object[] arguments);

    private delegate void CallbackAction(params object[] arguments);
}
