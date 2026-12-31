using System.Runtime.CompilerServices;
using Jint.Runtime.Interop;

namespace Jint.Tests.Runtime;

public class DelegateWrapperTests
{
    [Fact]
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
    /// Every compiled expression and every script function that converts to a delegate has a method of its own, so a cache
    /// that keeps them grows with every script a host runs.
    /// </summary>
    [Fact]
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
            DelegateMetadata.For(compiled.Method).Parameters.Should().ContainSingle().Which.ParameterType.Should().Be(typeof(int));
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
