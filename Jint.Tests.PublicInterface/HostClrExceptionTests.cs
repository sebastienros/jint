#nullable enable

using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// A host method that itself uses reflection and gets a target wrong raises <see cref="TargetException"/> from
/// inside its own body. Once <c>MethodBase.Invoke</c> has been entered that is indistinguishable from the
/// <see cref="TargetException"/> the invoke raises when <em>Jint's</em> receiver is wrong, so classifying it
/// from the exception rewrote the host's own failure into a TypeError and threw the CLR exception away — the
/// exact thing <see cref="JintException.TryGetClrException"/> exists to preserve. Receiver compatibility is
/// therefore decided before the invoke, and everything coming out of it is the host's.
/// </summary>
public class HostReflectingMethodTests
{
    private sealed class ReflectingHost
    {
        /// <summary>
        /// Two overloads keep the call on the reflection invoke lane on every target framework: the
        /// compiled-invoker fast lane is single-candidate only, and net472 has no such lane at all.
        /// </summary>
        public string Reflect() => Misdirect();

        public string Reflect(int unused) => Misdirect();

        private string Misdirect()
        {
            var method = typeof(string).GetMethod(nameof(string.ToUpperInvariant), Type.EmptyTypes)!;
            // deliberately the wrong target — the TargetException raises inside this method, not in Jint
            return (string) method.Invoke(this, null)!;
        }
    }

    private sealed class SingleMethodReflectingHost
    {
        public string Reflect()
        {
            var method = typeof(string).GetMethod(nameof(string.ToUpperInvariant), Type.EmptyTypes)!;
            return (string) method.Invoke(this, null)!;
        }
    }

    private sealed class UnrelatedHost
    {
        public int Unrelated => 1;
    }

    /// <summary>
    /// Behaves exactly like the default one, but is not it — enough for the engine to decline the compiled
    /// invoker lane, which is the configuration a host with any custom converter is in.
    /// </summary>
    private sealed class CustomTypeConverter(Engine engine) : DefaultTypeConverter(engine);

    [Fact]
    public void AHostMethodsOwnTargetExceptionIsNotMistakenForAReceiverMismatch()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("host", new ReflectingHost());

        var exception = Invoking(() => engine.Evaluate("host.Reflect()")).Should().Throw<JavaScriptException>().Which;

        exception.Message.Should().NotBe("Method 'Reflect' called on incompatible receiver");
        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeAssignableTo<TargetException>();
    }

    [Fact]
    public void TheSameHoldsWhenACustomTypeConverterDeclinesTheCompiledInvokerLane()
    {
        var engine = new Engine(options =>
        {
            options.CatchClrExceptions();
            options.SetTypeConverter(e => new CustomTypeConverter(e));
        });
        engine.SetValue("host", new SingleMethodReflectingHost());

        var exception = Invoking(() => engine.Evaluate("host.Reflect()")).Should().Throw<JavaScriptException>().Which;

        exception.Message.Should().NotBe("Method 'Reflect' called on incompatible receiver");
        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeAssignableTo<TargetException>();
    }

    [Fact]
    public void TheHostExceptionAlsoReachesAScriptCatchUnchanged()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("host", new ReflectingHost());

        engine.Evaluate("try { host.Reflect(); 'no error' } catch (e) { e instanceof TypeError }")
            .AsBoolean().Should().BeFalse("the host's own failure is not a receiver mismatch");
    }

    [Fact]
    public void AForeignReceiverStillSurfacesACatchableTypeErrorOnTheReflectionLane()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("host", new ReflectingHost());
        engine.SetValue("other", new UnrelatedHost());

        var exception = Invoking(() => engine.Evaluate("var f = host.Reflect; f.call(other)"))
            .Should().ThrowExactly<JavaScriptException>().Which;
        exception.Message.Should().Be("Method 'Reflect' called on incompatible receiver");

        engine.Evaluate("var g = host.Reflect; try { g.call(other); 'no error' } catch (e) { e instanceof TypeError }")
            .AsBoolean().Should().BeTrue();
    }

    [Fact]
    public void AForeignReceiverIsATypeErrorForASingleCandidateMethodToo()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("host", new SingleMethodReflectingHost());
        engine.SetValue("other", new UnrelatedHost());

        var exception = Invoking(() => engine.Evaluate("var f = host.Reflect; f.call(other)"))
            .Should().ThrowExactly<JavaScriptException>().Which;
        exception.Message.Should().Be("Method 'Reflect' called on incompatible receiver");
    }
}

/// <summary>
/// Behaviour contract for the originating CLR exception behind a JavaScript error. When
/// <c>CatchClrExceptions</c> turns a host exception into a script-catchable error, the exception itself is
/// recorded on the error object — host-only CLR state, never a JavaScript property — so it still reaches the
/// host through <see cref="JintException.TryGetClrException"/> after the error has crossed back out.
/// <para>
/// The error <em>value</em> is what carries it, because the .NET exception instance thrown inside the engine is
/// not the one the host catches: the interpreter reduces a throw to its error value and a fresh
/// <see cref="JavaScriptException"/> is built from that at the boundary. So these cover the crossings that
/// reconstruction goes through — nested frames, a script-level catch and rethrow, module evaluation, a rejected
/// promise — plus the script-visibility and cause-walking obligations the feature takes on.
/// </para>
/// </summary>
public class HostClrExceptionTests
{
    private sealed class HostFailure(string message, Exception? inner = null) : Exception(message, inner);

    private static Engine CreateEngine()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up", new InvalidOperationException("root cause"))));
        return engine;
    }

    [Fact]
    public void UncaughtHostExceptionReachesTheHostThroughTheJavaScriptError()
    {
        var engine = CreateEngine();

        var exception = Invoking(() => engine.Evaluate("boom()")).Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        var failure = clrException.Should().BeOfType<HostFailure>().Which;
        failure.Message.Should().Be("host blew up");
        failure.InnerException.Should().BeOfType<InvalidOperationException>();
        failure.StackTrace.Should().NotBeNull("the CLR stack trace is the reason for keeping the exception");
    }

    [Fact]
    public void SurvivesNestedScriptFrames()
    {
        var engine = CreateEngine();

        var exception = Invoking(() => engine.Evaluate("""
            function inner() { boom(); }
            function outer() { inner(); }
            outer();
            """)).Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<HostFailure>();
    }

    [Fact]
    public void SurvivesAScriptCatchingAndRethrowingTheSameValue()
    {
        var engine = CreateEngine();

        var exception = Invoking(() => engine.Evaluate("try { boom(); } catch (e) { throw e; }"))
            .Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<HostFailure>();
    }

    [Fact]
    public void SurvivesModuleEvaluation()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up")));
        engine.Modules.Add("failing", "boom();");

        var exception = Invoking(() => engine.Modules.Import("failing")).Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<HostFailure>();
    }

    [Fact]
    public void IsReachableThroughARejectedPromise()
    {
        var engine = CreateEngine();

        var rejection = Invoking(() => engine.Evaluate("(async () => { boom(); })()").UnwrapIfPromise())
            .Should().Throw<PromiseRejectedException>().Which;

        JintException.TryGetClrException(rejection, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<HostFailure>();
    }

    [Fact]
    public void FollowsAnErrorCauseChain()
    {
        var engine = CreateEngine();

        var exception = Invoking(() => engine.Evaluate("""
            try { boom(); } catch (e) { throw new Error('wrapped', { cause: e }); }
            """)).Should().Throw<JavaScriptException>().Which;

        exception.Message.Should().Be("wrapped");
        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<HostFailure>();
    }

    [Fact]
    public void ACauseCycleTerminates()
    {
        var engine = CreateEngine();

        var exception = Invoking(() => engine.Evaluate("""
            const a = new Error('a');
            const b = new Error('b', { cause: a });
            a.cause = b;
            throw b;
            """)).Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out var clrException).Should().BeFalse();
        clrException.Should().BeNull();
    }

    [Fact]
    public void AnAccessorValuedCauseIsNeverInvoked()
    {
        var engine = CreateEngine();

        var exception = Invoking(() => engine.Evaluate("""
            globalThis.getterRan = false;
            const e = new Error('wrapped');
            Object.defineProperty(e, 'cause', { get() { globalThis.getterRan = true; return new Error('x'); } });
            throw e;
            """)).Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out _).Should().BeFalse();
        engine.Evaluate("globalThis.getterRan").AsBoolean().Should().BeFalse();
    }

    [Fact]
    public void AScriptThatDiscardsTheErrorKeepsNothing()
    {
        var engine = CreateEngine();

        var exception = Invoking(() => engine.Evaluate("try { boom(); } catch (e) { throw new Error('unrelated'); }"))
            .Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out _).Should().BeFalse();
    }

    [Fact]
    public void IsInvisibleToTheRunningScript()
    {
        var engine = CreateEngine();

        engine.Evaluate("""
            let caught;
            try { boom(); } catch (e) { caught = e; }
            caught;
            """);

        engine.Evaluate("Object.getOwnPropertyNames(caught).join(',')").AsString()
            .Should().NotContain("clr", "the exception is CLR state, not a property");
        engine.Evaluate("Reflect.ownKeys(caught).length").AsNumber()
            .Should().Be(engine.Evaluate("Object.getOwnPropertyNames(caught).length").AsNumber());
        engine.Evaluate("Object.getOwnPropertySymbols(caught).length").AsNumber().Should().Be(0);
        engine.Evaluate("JSON.stringify(caught)").AsString().Should().Be("{}");
    }

    [Fact]
    public void ADecoratorSeesTheExceptionAlreadyAttached()
    {
        Exception? seenByDecorator = null;
        var engine = new Engine(options =>
        {
            options.CatchClrExceptions();
            options.DecorateClrExceptionErrors((_, error, clrException) =>
            {
                seenByDecorator = clrException;
                error.Set("code", "E_HOST");
            });
        });
        engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up")));

        var exception = Invoking(() => engine.Evaluate("boom()")).Should().Throw<JavaScriptException>().Which;

        seenByDecorator.Should().BeOfType<HostFailure>();
        exception.Error.AsObject().Get("code").AsString().Should().Be("E_HOST");
        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(seenByDecorator);
    }

    [Fact]
    public void HostCodeCanThrowAnErrorCarryingItsOwnException()
    {
        var engine = new Engine();
        var original = new HostFailure("XML parsing failed", new InvalidOperationException("unexpected token"));

        engine.SetValue("parse", new Action(() =>
            throw new JavaScriptException(engine.Intrinsics.Error, "XML parsing failed", original)));

        // Catchable by the script, exactly as an ordinary Error is - and without CatchClrExceptions.
        engine.Evaluate("let m; try { parse(); } catch (e) { m = e instanceof Error ? e.message : 'not an error'; } m")
            .AsString().Should().Be("XML parsing failed");

        var exception = Invoking(() => engine.Evaluate("parse()")).Should().Throw<JavaScriptException>().Which;
        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(original);
    }

    [Fact]
    public void HostThrownErrorTakesTheExceptionMessageWhenNoneIsGiven()
    {
        var engine = new Engine();
        var original = new HostFailure("XML parsing failed");

        engine.SetValue("parse", new Action(() =>
            throw new JavaScriptException(engine.Intrinsics.Error, null, original)));

        var exception = Invoking(() => engine.Evaluate("parse()")).Should().Throw<JavaScriptException>().Which;

        exception.Message.Should().Be("XML parsing failed");
        exception.Error.AsObject().Get("message").AsString().Should().Be("XML parsing failed");
    }

    [Theory]
    [InlineData("[2, 1].sort(fail);")]
    [InlineData("[2, 1].toSorted(fail);")]
    [InlineData("Array.prototype.sort.call({ length: 2, 0: 2, 1: 1 }, fail);")]
    [InlineData("new Uint8Array([2, 1]).sort(fail);")]
    [InlineData("new Uint8Array([2, 1]).toSorted(fail);")]
    public void AnExceptionThatScriptMayNotCatchLeavesASortAsItIs(string script)
    {
        var failure = new InvalidOperationException("host blew up", new HostFailure("root cause"));
        var engine = new Engine();
        engine.SetValue("fail", new Func<int, int, int>((_, _) => throw failure));

        Invoking(() => engine.Execute(script)).Should().Throw<InvalidOperationException>().Which.Should().BeSameAs(failure);
    }

    /// <summary>
    /// The exception passes four calls into the host on its way out. Once it is clear at the first of them that it is for the
    /// host, the others do not ask again.
    /// </summary>
    [Fact]
    public void TheHandlerIsAskedOnceForAnExceptionThatGoesToTheHost()
    {
        var failure = new HostFailure("host blew up");
        var asked = new List<Exception>();
        var engine = new Engine(options => options.Interop.ExceptionHandler = exception =>
        {
            asked.Add(exception);
            return false;
        });
        engine.SetValue("boom", new Action(() => throw failure));
        engine.SetValue("run", new Action<Action>(static x => x()));
        engine.SetValue("host", new Caller());
        const string Script = "run(() => host.Call(() => run(boom)));";

        Invoking(() => engine.Execute(Script)).Should().Throw<Exception>().Which.Should().BeSameAs(failure);
        asked.Should().Equal(failure);

        Invoking(() => engine.Execute(Script)).Should().Throw<Exception>().Which.Should().BeSameAs(failure);
        asked.Should().Equal(failure, failure);
    }

    /// <summary>The host reads the member itself, so there is no call of the engine that could end.</summary>
    [Fact]
    public void TheHandlerIsAskedEachTimeTheHostReadsAMember()
    {
        var asked = 0;
        var (engine, host, failure) = EngineWithUnreadableHost(() =>
        {
            asked++;
            return false;
        });

        Record.Exception(() => host.Get("Value")).Should().BeSameAs(failure);
        asked.Should().Be(1);

        Record.Exception(() => host.Get("Value")).Should().BeSameAs(failure);
        asked.Should().Be(2);

        Record.Exception(() => engine.Evaluate("host.Value;")).Should().BeSameAs(failure);
        asked.Should().Be(3);
    }

    /// <summary>
    /// A function of the host reads the member after or in a callback, whose end is not the end of the call of the script.
    /// </summary>
    [Theory]
    [InlineData("read(() => { });")]
    [InlineData("run(() => host.Value);")]
    [InlineData("run(() => read(() => { }));")]
    [InlineData("call(() => host.Value);")]
    public void TheHandlerIsAskedOnceWhenAFunctionWithACallbackReadsAMember(string script)
    {
        AssertTheHandlerIsAskedOnce(script, static (engine, x) => engine.Execute(x));
    }

    /// <summary>A job that the host starts by settling a promise runs outside of any call.</summary>
    [Theory]
    [InlineData("host.Value;")]
    [InlineData("read(() => { });")]
    [InlineData("run(() => host.Value);")]
    [InlineData("run(() => read(() => { }));")]
    [InlineData("call(() => host.Value);")]
    public void TheHandlerIsAskedOnceInAJobOutsideOfACall(string script)
    {
        AssertTheHandlerIsAskedOnce(script, static (engine, x) =>
        {
            var settled = engine.Advanced.RegisterPromise();
            engine.SetValue("settled", settled.Promise);
            engine.Execute($"settled.then(() => {{ {x} }});");
            settled.Resolve(JsValue.Undefined);
        });
    }

    private static void AssertTheHandlerIsAskedOnce(string script, Action<Engine, string> run)
    {
        var asked = 0;
        var (engine, host, failure) = EngineWithUnreadableHost(() => ++asked > 1);
        engine.SetValue("run", new Action<Action>(static x => x()));
        engine.SetValue("call", new Action<JsValue>(x => engine.Invoke(x)));
        engine.SetValue("read", new Action<Action>(x =>
        {
            x();
            host.Get("Value");
        }));

        Record.Exception(() => run(engine, $"var caught; try {{ {script} }} catch (e) {{ caught = e; }}")).Should().BeSameAs(failure);
        asked.Should().Be(1);

        // the call or the job is over, so the handler is asked again
        Record.Exception(() => host.Get("Value")).Should().BeOfType<JavaScriptException>();
        asked.Should().Be(2);
    }

    private static (Engine Engine, ObjectInstance Host, Exception Failure) EngineWithUnreadableHost(Func<bool> scriptMayCatch)
    {
        var failure = new HostFailure("host blew up");
        var engine = new Engine(options => options.Interop.ExceptionHandler = _ => scriptMayCatch());
        engine.SetValue("host", new Unreadable(failure));
        return (engine, engine.GetValue("host").AsObject(), failure);
    }

    public sealed class Unreadable(Exception failure)
    {
        public int Value => throw failure;
    }

    /// <summary>What a function of the host throws instead is another exception, so the handler decides about it too.</summary>
    [Fact]
    public void TheHandlerIsAskedForAnExceptionThatTakesThePlaceOfOneItLeft()
    {
        var engine = new Engine(options => options.Interop.ExceptionHandler = static exception => exception is FormatException);
        engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up")));
        engine.SetValue("replace", new Action<Action>(static x =>
        {
            try
            {
                x();
            }
            catch (HostFailure e)
            {
                throw new FormatException("replaced", e);
            }
        }));

        var error = Invoking(() => engine.Execute("replace(boom);")).Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(error, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<FormatException>();
    }

    public sealed class Caller
    {
        public void Call(Action x) => x();
    }

    /// <summary>
    /// Reflection reports arguments that do not fit with an <see cref="ArgumentException"/> too, but these fit. Only a
    /// converter of the host has an argument for a parameter by reference, or one that reflection still has to widen.
    /// </summary>
    [Theory]
    [InlineData("fail(1);")]
    [InlineData("failWide(1);")]
    [InlineData("host.Fail(1);")]
    [InlineData("host.FailGeneric(1, 1);")]
    [InlineData("host.FailWide(1, 1);")]
    [InlineData("host.FailEnum(1, 1);")]
    [InlineData("host.Wide = 1;")]
    public void AnArgumentExceptionOfAMemberThatReflectionCallsIsForTheHandler(string call)
    {
        var failure = new ArgumentException("host blew up");
        var engine = new Engine(options =>
        {
            options.Interop.ExceptionHandler = e => ReferenceEquals(e, failure);
            options.SetTypeConverter(static e => new LooseConverter(e));
        });
        engine.SetValue("fail", new ByReference(new Failing(failure).Fail));
        engine.SetValue("failWide", new Action<long>(_ => throw failure));
        engine.SetValue("host", new Failing(failure));

        engine.Evaluate($"let message; try {{ {call} }} catch (e) {{ message = e.message; }} message;").AsString().Should().Be("host blew up");
    }

    private delegate void ByReference(ref double value);

    /// <summary>Its values are not of the type they are for, but reflection takes them.</summary>
    private sealed class LooseConverter(Engine engine) : DefaultTypeConverter(engine)
    {
        public override bool TryConvert(object? value, Type type, IFormatProvider formatProvider, [NotNullWhen(true)] out object? converted)
        {
            var other = type.IsByRef ? type.GetElementType()! : type;
            if (type == typeof(long) || type.IsEnum)
            {
                other = typeof(int);
            }

            return base.TryConvert(value, other, formatProvider, out converted);
        }
    }

    public sealed class Failing(Exception failure)
    {
        public void Fail(ref double _) => throw failure;
        public void FailGeneric<T>(T _, ref double __) => throw failure;
        public void FailWide<T>(T _, long __) => throw failure;
        public void FailEnum<T>(T _, DayOfWeek __) => throw failure;
        public long Wide { set => throw failure; }
    }

    /// <summary>
    /// Reflection wraps what a member throws, and the handler decides about what is inside. The wrapper that the member throws
    /// itself is its exception.
    /// </summary>
    [Theory]
    [InlineData("hidden.Value;")]
    [InlineData("hidden.Value = 1;")]
    [InlineData("hidden.FailGeneric(1);")]
    [InlineData("fail(null);")]
    [InlineData("JSON.stringify(hidden);")]
    public void TheHandlerDecidesAboutATargetInvocationExceptionThatAMemberThrows(string script)
    {
        var failure = new TargetInvocationException(new FormatException("host blew up"));
        var asked = new List<Exception>();
        var engine = new Engine(options => options.Interop.ExceptionHandler = e =>
        {
            asked.Add(e);
            return e is FormatException;
        });
        engine.SetValue("hidden", new Hidden(failure));
        engine.SetValue("fail", new Action<Hidden?>(_ => throw failure));

        Record.Exception(() => engine.Execute($"try {{ {script} }} catch {{ }}")).Should().BeSameAs(failure);
        asked.Should().Equal(failure);
    }

    /// <summary>The engine cannot compile a call to a type that only this class sees, so it uses reflection.</summary>
    private sealed class Hidden(Exception failure)
    {
        public int Value { get => throw failure; set => throw failure; }
        public void FailGeneric<T>(T _) => throw failure;
        public object toJSON() => throw failure;
    }

    /// <summary>
    /// What a dictionary throws reaches the host in the wrapper of reflection, also when it is asked whether it has the key.
    /// </summary>
    [Theory]
    [InlineData("entries.x;")]
    [InlineData("delete entries.x;")]
    [InlineData("entries.hasOwnProperty('x');")]
    [InlineData("'x' in entries;")]
    public void AnExceptionOfADictionaryKeepsItsWrapper(string script)
    {
        foreach (var entries in new object[] { new Entries<string>(), new Entries<Hidden>() })
        {
            var engine = new Engine();
            engine.SetValue("entries", entries);

            Record.Exception(() => engine.Execute(script)).Should().BeOfType<TargetInvocationException>()
                .Which.InnerException.Should().BeOfType<FormatException>();
        }
    }

    /// <summary>So does what the engine runs to make a value of the host.</summary>
    [Theory]
    [InlineData("new FailingStruct();")]
    [InlineData("taker.takeFailingConstructor({ });")]
    [InlineData("taker.takeFailingConstructorWithDefault({ });")]
    [InlineData("taker.takeFailingSetter({ Value: 1 });")]
    public void AnExceptionOfAValueThatTheEngineMakesKeepsItsWrapper(string script)
    {
        var engine = new Engine();
        engine.SetValue("FailingStruct", typeof(FailingStruct));
        engine.SetValue("taker", new TakerOfFailing());

        Record.Exception(() => engine.Execute(script)).Should().BeOfType<TargetInvocationException>()
            .Which.InnerException.Should().BeOfType<FormatException>();
    }

    public readonly struct FailingStruct
    {
        public FailingStruct() => throw new FormatException("host blew up");
    }

    public sealed class FailingConstructor
    {
        public FailingConstructor() => throw new FormatException("host blew up");
    }

    public sealed class FailingConstructorWithDefault
    {
        public FailingConstructorWithDefault(string? _ = null) => throw new FormatException("host blew up");
    }

    public sealed class FailingSetter
    {
        public double Value { set => throw new FormatException("host blew up"); }
    }

    public sealed class TakerOfFailing
    {
        public void TakeFailingConstructor(FailingConstructor _) { }
        public void TakeFailingConstructorWithDefault(FailingConstructorWithDefault _) { }
        public void TakeFailingSetter(FailingSetter _) { }
    }

    public sealed class Entries<T> : IReadOnlyDictionary<string, T>
    {
        public T this[string key] => throw new KeyNotFoundException();
        public IEnumerable<string> Keys => ["x"];
        public IEnumerable<T> Values => [];
        public int Count => 1;
        public bool ContainsKey(string key) => throw new FormatException("host blew up");
        public IEnumerator<KeyValuePair<string, T>> GetEnumerator() => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public bool TryGetValue(string key, out T value)
        {
            value = default!;
            return false;
        }
    }

    /// <summary>
    /// Members of the host whose failure only means that they have no value to give: an indexer in front of a property, a
    /// conversion operator, and <see cref="IConvertible"/> while an overload is chosen. Each calls the script's
    /// <c>called</c>.
    /// </summary>
    private static readonly string[] _membersThatMayFail =
        ["bag.Name", "hiddenBag.Name", "taker.Take(source)", "taker.Choose(number)"];

    public static MatrixTheoryData<string, string> ALimitInsideAMemberThatMayFailReachesTheHostCases => new(_membersThatMayFail, ["spin();", "deep();", "cancel(); spin();"]);

    [Theory]
    [MemberData(nameof(ALimitInsideAMemberThatMayFailReachesTheHostCases))]
    public void ALimitInsideAMemberThatMayFailReachesTheHost(string member, string called)
    {
        using var cancellation = new CancellationTokenSource();
        var engine = EngineWithMembersThatMayFail(called, options =>
        {
            options.MaxStatements(1_000);
            options.Constraints.MaxRecursionDepth = 32;
            options.CancellationToken(cancellation.Token);
        });
        engine.SetValue("cancel", new Action(cancellation.Cancel));

        var failure = Record.Exception(() => engine.Execute($"var caught; try {{ {member}; }} catch (e) {{ caught = e; }}"));

        failure.Should().BeOfType(called switch
        {
            "spin();" => typeof(StatementsCountOverflowException),
            "deep();" => typeof(RecursionDepthOverflowException),
            _ => typeof(ExecutionCanceledException),
        });
        engine.GetValue("caught").IsUndefined().Should().BeTrue();
    }

    [Theory]
    [InlineData("bag.Name", "property")]
    [InlineData("hiddenBag.Name", "property")]
    [InlineData("taker.Take(source)", "TypeError: No public methods with the specified arguments were found.")]
    [InlineData("taker.Choose(number)", "TypeError: No public methods with the specified arguments were found.")]
    public void AnErrorInsideAMemberThatMayFailMeansThatItHasNoValue(string member, string expected)
    {
        var engine = EngineWithMembersThatMayFail("throw new Error('no value');");

        engine.Evaluate($"let result; try {{ result = {member}; }} catch (e) {{ result = String(e); }} result;").AsString().Should().Be(expected);
    }

    private static Engine EngineWithMembersThatMayFail(string called, Action<Options>? configure = null)
    {
        var engine = new Engine(options => configure?.Invoke(options));
        engine.Execute($"function spin() {{ for (;;) {{ }} }} function deep() {{ deep(); }} function called() {{ {called} }}");
        var call = new Action(() => engine.Invoke("called"));
        engine.SetValue("bag", new Bag(call));
        engine.SetValue("hiddenBag", new HiddenBag(call));
        engine.SetValue("taker", new Taker());
        engine.SetValue("source", new Source(call));
        engine.SetValue("number", new Number(call));
        return engine;
    }

    public sealed class Bag(Action call)
    {
        public string this[string _] { get { call(); return "indexer"; } }
        public string Name => "property";
    }

    /// <summary>The engine cannot compile a call to a type that only this class sees, so it uses reflection.</summary>
    private sealed class HiddenBag(Action call)
    {
        public string this[string _] { get { call(); return "indexer"; } }
        public string Name => "property";
    }

    public sealed class Taker
    {
        public string Take(Target _) => "taken";
        public string Choose(int _) => "number";
        public string Choose(Target _) => "target";
    }

    public sealed class Target;

    public sealed class Source(Action call)
    {
        private readonly Action _call = call;

        public static implicit operator Target(Source source)
        {
            source._call();
            return new Target();
        }
    }

    public sealed class Number(Action call) : IConvertible
    {
        public int ToInt32(IFormatProvider? provider) { call(); return 1; }

        public TypeCode GetTypeCode() => TypeCode.Object;
        public bool ToBoolean(IFormatProvider? provider) => throw new InvalidCastException();
        public byte ToByte(IFormatProvider? provider) => throw new InvalidCastException();
        public char ToChar(IFormatProvider? provider) => throw new InvalidCastException();
        public DateTime ToDateTime(IFormatProvider? provider) => throw new InvalidCastException();
        public decimal ToDecimal(IFormatProvider? provider) => throw new InvalidCastException();
        public double ToDouble(IFormatProvider? provider) => throw new InvalidCastException();
        public short ToInt16(IFormatProvider? provider) => throw new InvalidCastException();
        public long ToInt64(IFormatProvider? provider) => throw new InvalidCastException();
        public sbyte ToSByte(IFormatProvider? provider) => throw new InvalidCastException();
        public float ToSingle(IFormatProvider? provider) => throw new InvalidCastException();
        public string ToString(IFormatProvider? provider) => throw new InvalidCastException();
        public object ToType(Type conversionType, IFormatProvider? provider) => throw new InvalidCastException();
        public ushort ToUInt16(IFormatProvider? provider) => throw new InvalidCastException();
        public uint ToUInt32(IFormatProvider? provider) => throw new InvalidCastException();
        public ulong ToUInt64(IFormatProvider? provider) => throw new InvalidCastException();
    }

    [Fact]
    public void AnErrorWithNoClrOriginReportsNothing()
    {
        var engine = new Engine();

        var exception = Invoking(() => engine.Evaluate("throw new Error('plain')")).Should().Throw<JavaScriptException>().Which;

        JintException.TryGetClrException(exception, out var clrException).Should().BeFalse();
        clrException.Should().BeNull();
    }

    [Fact]
    public void NullAndUnrelatedExceptionsAreAccepted()
    {
        JintException.TryGetClrException(null, out _).Should().BeFalse();
        JintException.TryGetClrException(new InvalidOperationException(), out _).Should().BeFalse();
    }

    [Fact]
    public void ChainingIsOffByDefault()
    {
        var engine = CreateEngine();

        var exception = Invoking(() => engine.Evaluate("boom()")).Should().Throw<JavaScriptException>().Which;

        // The inner exception is the private wrapper carrying the JavaScript stack, and nothing beyond it.
        exception.InnerException.Should().NotBeNull();
        exception.InnerException!.InnerException.Should().BeNull();
        exception.ToString().Should().NotContain("HostFailure");
        exception.ToString().Should().NotContain("--- End of inner exception stack trace ---\r\n   --- End of");
    }

    [Fact]
    public void ChainingSurfacesTheExceptionToInnerExceptionWalkers()
    {
        var engine = new Engine(options =>
        {
            options.CatchClrExceptions();
            options.ChainClrExceptions();
        });
        engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up", new InvalidOperationException("root cause"))));

        var exception = Invoking(() => engine.Evaluate("boom()")).Should().Throw<JavaScriptException>().Which;

        // JavaScriptException -> wrapper (JavaScript stack) -> the host exception -> its own inner chain.
        var chained = exception.InnerException!.InnerException.Should().BeOfType<HostFailure>().Which;
        chained.InnerException.Should().BeOfType<InvalidOperationException>();

        var rendered = exception.ToString();
        rendered.Should().Contain("host blew up");
        rendered.Should().Contain(nameof(HostFailure));
        rendered.Should().Contain("root cause");
    }

    [Fact]
    public void ChainingKeepsTheClrStackOutOfTheJavaScriptErrorString()
    {
        var engine = new Engine(options =>
        {
            options.CatchClrExceptions();
            options.ChainClrExceptions();
        });
        engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up", new InvalidOperationException("root cause"))));

        var exception = Invoking(() => engine.Evaluate("function inner() { boom(); } inner();"))
            .Should().Throw<JavaScriptException>().Which;

        // GetJavaScriptErrorString is what a host shows a script author: the JavaScript error and its
        // JavaScript frames, never the host's .NET stack
        var errorString = exception.GetJavaScriptErrorString();
        errorString.Should().StartWith("Error: host blew up");
        errorString.Should().Contain("at inner", "the JavaScript frames are what this accessor is for");
        errorString.Should().NotContain(nameof(HostFailure));
        errorString.Should().NotContain("root cause");
        errorString.Should().NotContain("End of inner exception stack trace");

        // and everything the option promises is untouched
        exception.ToString().Should().Contain(nameof(HostFailure));
        exception.InnerException!.InnerException.Should().BeOfType<HostFailure>();
        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<HostFailure>();
    }

    [Fact]
    public void TheJavaScriptErrorStringIsTheSameWhetherChainingIsOnOrOff()
    {
        static string Render(bool chain)
        {
            var engine = new Engine(options =>
            {
                options.CatchClrExceptions();
                options.ChainClrExceptions(chain);
            });
            engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up")));

            return Invoking(() => engine.Evaluate("function inner() { boom(); } inner();"))
                .Should().Throw<JavaScriptException>().Which.GetJavaScriptErrorString();
        }

        Render(chain: true).Should().Be(Render(chain: false));
    }

    [Fact]
    public void ChainingLeavesGetBaseExceptionAlone()
    {
        var engine = new Engine(options =>
        {
            options.CatchClrExceptions();
            options.ChainClrExceptions();
        });
        engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up")));

        var exception = Invoking(() => engine.Evaluate("boom()")).Should().Throw<JavaScriptException>().Which;

        exception.GetBaseException().Should().BeSameAs(exception);
    }

    [Fact]
    public void ChainingDoesNotChangeWhatTheScriptSees()
    {
        var engine = new Engine(options =>
        {
            options.CatchClrExceptions();
            options.ChainClrExceptions();
        });
        engine.SetValue("boom", new Action(() => throw new HostFailure("host blew up")));

        engine.Evaluate("let caught; try { boom(); } catch (e) { caught = e; }");

        engine.Evaluate("caught instanceof Error").AsBoolean().Should().BeTrue();
        engine.Evaluate("caught.message").AsString().Should().Be("host blew up");
        engine.Evaluate("JSON.stringify(caught)").AsString().Should().Be("{}");
    }

    [Fact]
    public void AThrownNonErrorValueReportsNothing()
    {
        var engine = new Engine();

        var exception = Invoking(() => engine.Evaluate("throw 'a string'")).Should().Throw<JavaScriptException>().Which;

        exception.Error.Should().BeOfType<JsString>();
        JintException.TryGetClrException(exception, out _).Should().BeFalse();
    }
}
