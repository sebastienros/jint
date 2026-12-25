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

    private static void RegisterCallback(CallbackAction callback, params object[] arguments)
    {
        callback.Invoke(arguments);
    }

    private delegate void RegisterCallbackDelegate(CallbackAction callback, params object[] arguments);

    private delegate void CallbackAction(params object[] arguments);
}
