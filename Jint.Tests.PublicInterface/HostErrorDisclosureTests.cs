using Jint.Native;
using Jint.Native.Symbol;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.Runtime.Modules;
using System.Runtime.CompilerServices;


#nullable enable

namespace Jint.Tests.PublicInterface;

public class HostErrorDisclosureTests
{
    private const string Secret = "password=correct-horse; /srv/private/app.js; https://user:token@internal.example/module.js";

    private sealed class HostFailure(Exception? inner = null) : Exception(Secret, inner);

    private sealed class SecretApi
    {
        public SecretApi(string value)
        {
        }

        public void Invoke(string value)
        {
        }
    }

    private sealed class DeferredLoader : IAsyncModuleLoader
    {
        public ModuleLoadCompletion? Completion { get; private set; }

        public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, new Uri("https://user:token@internal.example/module.js"), SpecifierType.RelativeOrAbsolute);

        public ModuleRecord LoadModule(Engine engine, ResolvedSpecifier resolved)
            => throw new InvalidOperationException("Synchronous loading is not used.");

        public void LoadModuleAsync(Engine engine, ResolvedSpecifier resolved, ModuleLoadCompletion completion)
            => Completion = completion;
    }

    private sealed class FaultedTaskLoader(Exception exception) : AsyncModuleLoader
    {
        public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, new Uri("https://user:token@internal.example/module.js"), SpecifierType.RelativeOrAbsolute);

        protected override Task<string> LoadModuleContentsAsync(
            Engine engine,
            ResolvedSpecifier resolved,
            CancellationToken cancellationToken)
            => Task.FromException<string>(exception);
    }

    private sealed class CanceledTaskLoader : AsyncModuleLoader
    {
        private readonly CancellationToken _cancellationToken;

        public CanceledTaskLoader()
        {
            using var source = new CancellationTokenSource();
            source.Cancel();
            _cancellationToken = source.Token;
        }

        public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.Bare);

        protected override Task<string> LoadModuleContentsAsync(
            Engine engine,
            ResolvedSpecifier resolved,
            CancellationToken cancellationToken)
            => Task.FromCanceled<string>(_cancellationToken);
    }

    private sealed class ThrowingSynchronousLoader(Exception exception) : ModuleLoader
    {
        public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, new Uri("https://user:token@internal.example/module.js"), SpecifierType.RelativeOrAbsolute);

        protected override string LoadModuleContents(Engine engine, ResolvedSpecifier resolved) => throw exception;
    }

    private sealed class ReimplementedModuleLoader : ModuleLoader, IModuleLoader
    {
        public override ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => new(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.Bare);

        protected override string LoadModuleContents(Engine engine, ResolvedSpecifier resolved)
            => "export const unused = true;";

        ModuleRecord IModuleLoader.LoadModule(Engine engine, ResolvedSpecifier resolved)
            => throw new JavaScriptException(engine.Intrinsics.Error, Secret);
    }

    private sealed class ThrowingResolveLoader : IAsyncModuleLoader
    {
        public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
            => throw new JavaScriptException(new JsString(Secret));

        public ModuleRecord LoadModule(Engine engine, ResolvedSpecifier resolved)
            => throw new InvalidOperationException("Resolve must fail first.");

        public void LoadModuleAsync(Engine engine, ResolvedSpecifier resolved, ModuleLoadCompletion completion)
            => throw new InvalidOperationException("Resolve must fail first.");
    }

    [Test]
    public void CaughtHostExceptionsAreGenericToScriptButCompleteToHost()
    {
        var original = new HostFailure(new InvalidOperationException("inner-secret"));
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("fail", new Action(() => throw original));

        engine.Evaluate("try { fail(); } catch (e) { e.message }").AsString()
            .Should().Be("A host operation failed.");

        var exception = Invoking(() => engine.Evaluate("fail()")).Should().Throw<JavaScriptException>().Which;
        exception.GetJavaScriptErrorString().Should().NotContain(Secret).And.NotContain("inner-secret");
        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(original);
        clrException!.InnerException!.Message.Should().Be("inner-secret");
    }

    [Test]
    public void DetailedDevelopmentOptInRestoresHostExceptionMessages()
    {
        var engine = new Engine(options => options.CatchClrExceptions().ExposeDetailedErrors());
        engine.SetValue("fail", new Action(() => throw new HostFailure()));

        engine.Evaluate("try { fail(); } catch (e) { e.message }").AsString().Should().Be(Secret);
    }

    // TypeConverter has no engine to make an error with, so what it throws is not a JavaScriptException, but script gets the
    // same kind of error from it. The message is as hidden as that of any other exception: it can quote a value of the host.
    [TestCase("toNumber(Symbol())", "TypeError", "Cannot convert a Symbol value to a number")]
    [TestCase("toBigInt('x')", "SyntaxError", "Cannot convert x to a BigInt")]
    [TestCase("throwTypeError()", "TypeError", "of the host")]
    public void AJavaScriptErrorFromAHostFunctionKeepsItsKind(string call, string kind, string message)
    {
        Engine Create(Action<Options> configure)
        {
            var engine = new Engine(configure);
            engine.SetValue("toNumber", new Func<JsValue, double>(TypeConverter.ToNumber));
            engine.SetValue("toBigInt", new Action<JsValue>(value => TypeConverter.ToBigInt(value)));
            engine.SetValue("throwTypeError", new Action(() => throw new JavaScriptException(engine.Intrinsics.TypeError, message)));
            return engine;
        }

        string Caught(Engine engine)
            => engine.Evaluate($"try {{ {call}; }} catch (e) {{ [e.constructor === {kind}, e.name, e.message].join() }}").AsString();

        var catching = Create(options => options.CatchClrExceptions());

        Caught(Create(_ => { })).Should().Be($"true,{kind},{message}");
        Caught(catching).Should().Be($"true,{kind},A host operation failed.");
        Caught(Create(options => options.CatchClrExceptions().ExposeDetailedErrors())).Should().Be($"true,{kind},{message}");

        var exception = Invoking(() => catching.Evaluate(call)).Should().Throw<JavaScriptException>().Which;
        JintException.TryGetClrException(exception, out var original).Should().BeTrue();
        original!.Message.Should().Be(message);
    }

    private static string CaughtError(Engine engine, string call)
        => engine.Evaluate($"try {{ {call}; 'no error' }} catch (e) {{ [e instanceof TypeError, e.name, e.message].join() }}").AsString();

    // The same kind of error as above, but raised by a function of Jint itself: it quotes nothing of the host, so script reads
    // it as it does without the option.
    [TestCase("new Intl.NumberFormat('en').format(Symbol())", "Cannot convert a Symbol value to a number")]
    [TestCase("new Intl.DateTimeFormat('en').format(Symbol())", "Cannot convert a Symbol value to a number")]
    [TestCase("new Intl.Collator('en').compare('a', Symbol())", "Cannot convert a Symbol value to a string")]
    [TestCase("RegExp.input = Symbol()", "Cannot convert a Symbol value to a string")]
    [TestCase("importNamespace(Symbol())", "Cannot convert a Symbol value to a string")]
    [TestCase("require(Symbol())", "Cannot convert a Symbol value to a string")]
#if NET8_0_OR_GREATER
    [TestCase("setTimeout(() => {}, Symbol())", "Cannot convert a Symbol value to a number")]
    [TestCase("URL.revokeObjectURL(Symbol())", "Cannot convert a Symbol value to a string")]
#endif
    public void ABuiltInsOwnErrorKeepsItsMessage(string call, string message)
    {
        static Engine Create(Action<Options> configure) => new(options =>
        {
            options.AllowClr();
            options.UseModules(new DeferredLoader());
            options.Modules.RegisterRequire = true;
#if NET8_0_OR_GREATER
            options.UseWebApis();
#endif
            configure(options);
        });

        CaughtError(Create(_ => { }), call).Should().Be($"true,TypeError,{message}");
        CaughtError(Create(options => options.CatchClrExceptions()), call).Should().Be($"true,TypeError,{message}");
    }

    private sealed class ConvertingFunction(Engine engine) : HostFunction(engine, "hostFunction")
    {
        protected override JsValue Invoke(JsValue thisObject, JsValue[] arguments) => TypeConverter.ToNumber(JsSymbol());
    }

    private sealed class ConvertingHost : List<int>, IDisposable
    {
        public void Dispose() => TypeConverter.ToNumber(JsSymbol());
    }

    private sealed class ConvertingLoader : IModuleLoader
    {
        public ResolvedSpecifier Resolve(string? referencingModuleLocation, ModuleRequest moduleRequest)
        {
            if (moduleRequest.Specifier == "refused")
            {
                TypeConverter.ToNumber(JsSymbol());
            }

            return new(moduleRequest, moduleRequest.Specifier, Uri: null, SpecifierType.Bare);
        }

        public ModuleRecord LoadModule(Engine engine, ResolvedSpecifier resolved)
        {
            TypeConverter.ToNumber(JsSymbol());
            throw new InvalidOperationException("The conversion must fail first.");
        }
    }

    private static JsValue JsSymbol() => GlobalSymbolRegistry.Iterator;

    private static readonly JsObjectShape _convertingShape = new JsObjectShape.Builder()
        .Method("shapeMethod", (_, _) => TypeConverter.ToNumber(JsSymbol()))
        .Build();

    // Every way a host gives script a function that raises such an error itself, called by the script and by a built-in.
    [TestCase("clrFunction()")]
    [TestCase("hostFunction()")]
    [TestCase("shape.shapeMethod()")]
    [TestCase("exported()")]
    [TestCase("disposable[Symbol.dispose]()")]
    [TestCase("new Intl.NumberFormat('en').format({ valueOf: clrFunction })")]
    [TestCase("new Intl.NumberFormat('en').format({ valueOf: hostFunction })")]
    [TestCase("new Intl.NumberFormat('en').format({ valueOf: delegate })")]
    [TestCase("new Intl.Collator('en').compare({ toString: clrFunction }, 'a')")]
    [TestCase("require('refused')")]
    [TestCase("require('module')")]
    public void AHostFunctionsErrorStaysHiddenInsideABuiltInToo(string call)
    {
        const string Message = "Cannot convert a Symbol value to a number";

        static Engine Create(Action<Options> configure)
        {
            var engine = new Engine(options =>
            {
                options.UseModules(new ConvertingLoader());
                options.Modules.RegisterRequire = true;
                configure(options);
            });
            engine.SetValue("clrFunction", new ClrFunction(engine, "clrFunction", (_, _) => TypeConverter.ToNumber(JsSymbol())));
            engine.SetValue("hostFunction", new ConvertingFunction(engine));
            engine.SetValue("delegate", new Func<double>(() => TypeConverter.ToNumber(JsSymbol())));
            engine.SetValue("shape", _convertingShape.Instantiate(engine));
            engine.SetValue("disposable", new ConvertingHost());
            engine.Modules.Add("host", builder => builder.ExportFunction("exported", () => TypeConverter.ToNumber(JsSymbol())));
            engine.SetValue("exported", engine.Modules.Import("host").Get("exported"));
            return engine;
        }

        CaughtError(Create(options => options.CatchClrExceptions()), call).Should().StartWith("true,TypeError,").And.NotContain(Message);
        CaughtError(Create(options => options.CatchClrExceptions().ExposeDetailedErrors()), call).Should().Be($"true,TypeError,{Message}");
    }

    [Test]
    public void NullJavaScriptExceptionMessageUsesTheSafeDefault()
    {
        var original = new HostFailure();
        var engine = new Engine();
        engine.SetValue("fail", new Action(() =>
            throw new JavaScriptException(engine.Intrinsics.Error, message: null, original)));

        var exception = Invoking(() => engine.Evaluate("fail()")).Should().Throw<JavaScriptException>().Which;
        exception.GetJavaScriptErrorString().Should().NotContain(Secret);
        JintException.TryGetClrException(exception, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(original);
    }

    [Test]
    public void HostCancellationIsNeverConvertedIntoAScriptError()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("cancel", new Action(() => throw new OperationCanceledException(Secret)));

        Invoking(() => engine.Evaluate("try { cancel(); } catch (e) { 'caught'; }"))
            .Should().Throw<OperationCanceledException>();
    }

    // A host Task reaches script as a promise whatever the options say, and so does a promise the host settles itself: their
    // failure is always a rejection. What script reads from that has to be what it reads from a method that throws:
    // https://github.com/sebastienros/jint/pull/3051
    [TestCase(false)]
    [TestCase(true)]
    public async Task AnAsynchronousFailureIsGenericToScriptButCompleteToHost(bool catchClrExceptions)
    {
        var original = new HostFailure(new InvalidOperationException("inner-secret"));
        var engine = new Engine(options =>
        {
            if (catchClrExceptions)
            {
                options.CatchClrExceptions();
            }
        });
        engine.SetValue("fail", new Func<Task>(() => Task.FromException(original)));
        engine.SetValue("failLater", new Func<Task<int>>(async () =>
        {
            await Task.Yield();
            throw original;
        }));
#if !NETFRAMEWORK
        engine.SetValue("failValueTask", new Func<ValueTask<int>>(() => ValueTask.FromException<int>(original)));
#else
        engine.Execute("var failValueTask = fail;");
#endif
        engine.SetValue("failManually", new Func<JsValue>(() => RejectedWith(engine, original)));

        foreach (var name in new[] { "fail", "failLater", "failValueTask", "failManually" })
        {
            var caught = await engine.EvaluateAsync($$"""
                (async () => {
                    try { await {{name}}(); } catch (e) {
                        return [e instanceof Error, e.name, e.message, e.InnerException, e.StackTrace, Object.keys(e), String(e.stack).includes('secret')].join('|');
                    }
                })()
                """);
            caught.AsString().Should().Be("true|Error|A host operation failed.||||false", name);

            var rejection = (await Awaiting(() => engine.EvaluateAsync($"{name}()")).Should().ThrowAsync<PromiseRejectedException>()).Which;
            rejection.Message.Should().NotContain(Secret).And.NotContain("inner-secret");
            JintException.TryGetClrException(rejection, out var clrException).Should().BeTrue();
            clrException.Should().BeSameAs(original);
        }
    }

    [Test]
    public async Task DetailedDevelopmentOptInRestoresTheMessageOfAnAsynchronousFailure()
    {
        var engine = new Engine(options => options.ExposeDetailedErrors());
        engine.SetValue("fail", new Func<Task>(() => Task.FromException(new HostFailure())));
        engine.SetValue("failManually", new Func<JsValue>(() => RejectedWith(engine, new HostFailure())));

        foreach (var name in new[] { "fail", "failManually" })
        {
            var caught = await engine.EvaluateAsync($"{name}().catch(e => [e instanceof Error, e.message].join())");
            caught.AsString().Should().Be($"true,{Secret}", name);
        }
    }

    // A synchronous method that throws one of these ends the run. A host that passes it to reject has chosen a rejection.
    [Test]
    public async Task AHostPromiseRejectedWithATimeoutOrACancellationIsAnErrorThatScriptCanCatch()
    {
        foreach (var exception in new Exception[] { new TimeoutException(Secret), new OperationCanceledException(Secret) })
        {
            var engine = new Engine();
            engine.SetValue("fail", new Func<JsValue>(() => RejectedWith(engine, exception)));

            (await engine.EvaluateAsync("fail().catch(e => [e instanceof Error, e.message].join())")).AsString()
                .Should().Be("true,A host operation failed.");
        }
    }

    private static JsValue RejectedWith(Engine engine, Exception reason)
    {
        var (promise, _, reject) = engine.Tasks.RegisterPromise();
        reject(reason);
        return promise;
    }

    [Test]
    public async Task ATaskWithSeveralFailuresKeepsThemAllForTheHost()
    {
        var failures = new Exception[] { new HostFailure(), new InvalidOperationException("inner-secret") };
        var engine = new Engine();
        engine.SetValue("fail", new Func<Task>(() => Task.WhenAll(failures.Select(Task.FromException))));

        (await engine.EvaluateAsync("fail().catch(e => e.message)")).AsString().Should().Be("A host operation failed.");

        var rejection = (await Awaiting(() => engine.EvaluateAsync("fail()")).Should().ThrowAsync<PromiseRejectedException>()).Which;
        JintException.TryGetClrException(rejection, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<AggregateException>().Which.InnerExceptions.Should().Equal(failures);
    }

    // Unlike the cancellation a synchronous method throws, that of a Task is the outcome of one operation and does not end the run.
    [Test]
    public async Task ACancelledTaskIsAnErrorThatScriptCanCatch()
    {
        var engine = new Engine();
        engine.SetValue("cancel", new Func<Task>(() => Task.FromCanceled(new CancellationToken(canceled: true))));

        (await engine.EvaluateAsync("cancel().catch(e => [e instanceof Error, e.message].join())")).AsString()
            .Should().Be("true,A host operation failed.");

        var rejection = (await Awaiting(() => engine.EvaluateAsync("cancel()")).Should().ThrowAsync<PromiseRejectedException>()).Which;
        JintException.TryGetClrException(rejection, out var clrException).Should().BeTrue();
        clrException.Should().BeOfType<TaskCanceledException>();
    }

    [TestCase("toNumber(Symbol())", "TypeError", "Cannot convert a Symbol value to a number")]
    [TestCase("throwTypeError()", "TypeError", "of the host")]
    [TestCase("rejectWithTypeError()", "TypeError", "of the host")]
    public async Task AJavaScriptErrorFromAnAsynchronousFailureIsWhatASynchronousMethodGives(string call, string kind, string message)
    {
        async Task<string> Caught(Action<Options> configure)
        {
            var engine = new Engine(configure);
            engine.SetValue("toNumber", new Func<JsValue, Task>(value => Run(() => TypeConverter.ToNumber(value))));
            engine.SetValue("throwTypeError", new Func<Task>(() => Run(() => throw new JavaScriptException(engine.Intrinsics.TypeError, message))));
            engine.SetValue("rejectWithTypeError", new Func<JsValue>(() => RejectedWith(engine, new JavaScriptException(engine.Intrinsics.TypeError, message))));
            return (await engine.EvaluateAsync($"{call}.catch(e => [e.constructor === {kind}, e.name, e.message].join())")).AsString();
        }

#pragma warning disable CS1998 // the exception has to become the Task's
        static async Task Run(Action action) => action();
#pragma warning restore CS1998

        (await Caught(_ => { })).Should().Be($"true,{kind},{message}");
        (await Caught(options => options.CatchClrExceptions())).Should().Be($"true,{kind},A host operation failed.");
        (await Caught(options => options.CatchClrExceptions().ExposeDetailedErrors())).Should().Be($"true,{kind},{message}");
    }

    // What the callback of a synchronous method throws comes back to script as the same value, and so does this.
    [Test]
    public async Task WhatScriptItselfThrewComesBackThroughAHostTask()
    {
        // TaskInterop, because without it a callback is not waited for.
        var engine = new Engine(options => options.ExperimentalFeatures = ExperimentalFeature.TaskInterop);
        engine.SetValue("run", new Func<Func<Task>, Task>(async callback => await callback()));

        var result = await engine.EvaluateAsync("""
            (async () => {
                const error = new RangeError('of the script');
                const caught = [];
                try { await run(() => { throw error; }); } catch (e) { caught.push(e === error); }
                try { await run(async () => { throw error; }); } catch (e) { caught.push(e === error); }
                return caught.join();
            })()
            """);

        result.AsString().Should().Be("true,true");
    }

    [Test]
    public async Task TheErrorDecoratorReceivesAnAsynchronousFailure()
    {
        var original = new HostFailure();
        var decorated = new List<Exception>();
        var engine = new Engine(options => options.Interop.ClrExceptionErrorDecorator = (_, error, exception) =>
        {
            decorated.Add(exception);
            error.Set("code", "HOST_FAILED");
        });
        engine.SetValue("fail", new Func<Task>(() => Task.FromException(original)));
        engine.SetValue("failManually", new Func<JsValue>(() => RejectedWith(engine, original)));

        (await engine.EvaluateAsync("fail().catch(e => e.code)")).AsString().Should().Be("HOST_FAILED");
        (await engine.EvaluateAsync("failManually().catch(e => e.code)")).AsString().Should().Be("HOST_FAILED");
        decorated.Should().Equal(original, original);
    }

    [Test]
    public void ATaskSettlesInTheRealmThatCalledIt()
    {
        var engine = new Engine();
        var realm = engine.Intrinsics.ShadowRealm.Construct();
        realm.SetValue("fail", new Func<Task>(() => Task.FromException(new HostFailure())));
        realm.SetValue("load", new Func<Task<Uri>>(() => Task.FromResult(new Uri("https://example.org/"))));

        realm.Evaluate("""
            var seen = [];
            fail().catch(e => { seen.push(e instanceof Error); });
            load().then(value => { seen.push(value instanceof Object); });
            0;
            """);
        engine.Tasks.ProcessTasks();

        realm.Evaluate("seen.join()").AsString().Should().Be("true,true");
    }

    [Test]
    public void ResolutionFailuresHideTypesAndSignaturesByDefault()
    {
        ClrResolutionErrorInfo? resolution = null;
        var engine = new Engine(options => options.Interop.ClrResolutionErrorDecorator = (_, _, info) => resolution = info);
        engine.SetValue("api", new SecretApi("value"));
        engine.SetValue("SecretCtor", TypeReference.CreateTypeReference<SecretApi>(engine));

        var methodError = Invoking(() => engine.Evaluate("api.Invoke(1, 2)"))
            .Should().Throw<JavaScriptException>().Which;
        var constructorError = Invoking(() => engine.Evaluate("new SecretCtor(1, 2)"))
            .Should().Throw<JavaScriptException>().Which;

        methodError.Message.Should().Be("No public methods with the specified arguments were found.");
        constructorError.Message.Should().Be("Could not resolve a constructor for the specified arguments.");
        methodError.Message.Should().NotContain(nameof(SecretApi)).And.NotContain("Invoke(String");
        constructorError.Message.Should().NotContain(nameof(SecretApi)).And.NotContain("SecretApi(String");

        JintException.TryGetClrType(methodError, out var type).Should().BeTrue();
        type.Should().Be(typeof(SecretApi));
        resolution.Should().NotBeNull();
        resolution!.DetailedMessage.Should().Contain(nameof(SecretApi)).And.Contain("SecretApi(String value)");
    }

    [Test]
    public void SetErrorExceptionIsGenericAndRetainsTheOriginal()
    {
        var original = new HostFailure(new InvalidOperationException("inner-secret"));
        var loader = new DeferredLoader();
        var engine = new Engine(options => options.UseModules(loader));
        var import = engine.Modules.StartImport("https://user:token@internal.example/module.js");

        loader.Completion!.SetError(original);
        engine.Tasks.ProcessTasks();

        import.Error!.Get("message").AsString().Should().Be("Could not load module.");
        import.Error.Get("message").AsString().Should().NotContain("internal.example").And.NotContain("/srv/private");
        var rejection = Invoking(() => import.GetResult()).Should().Throw<PromiseRejectedException>().Which;
        JintException.TryGetClrException(rejection, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(original);
    }

    [Test]
    public void ModuleParseFailuresHideCanonicalUrlsAndPaths()
    {
        var loader = new DeferredLoader();
        var decoratorCalls = 0;
        var engine = new Engine(options =>
        {
            options.UseModules(loader);
            options.Interop.ClrExceptionErrorDecorator = (_, _, _) => decoratorCalls++;
        });
        var import = engine.Modules.StartImport("https://user:token@internal.example/private/module.js");

        loader.Completion!.SetSource("export const = invalid;");
        engine.Tasks.ProcessTasks();

        import.Error!.Get("message").AsString().Should().Be("Could not load module.");
        import.Error.Get("stack").AsString().Should().NotContain("internal.example").And.NotContain("/private/");
        var rejection = Invoking(() => import.GetResult()).Should().Throw<PromiseRejectedException>().Which;
        JintException.TryGetClrException(rejection, out var parserException).Should().BeTrue();
        parserException.Should().NotBeNull();
        decoratorCalls.Should().Be(1);
    }

    [Test]
    public void ModuleErrorDecoratorReceivesOriginalBeforeCustomizingSafeError()
    {
        Exception? decorated = null;
        var decoratorCalls = 0;
        var original = new HostFailure();
        var loader = new DeferredLoader();
        var engine = new Engine(options =>
        {
            options.UseModules(loader);
            options.Interop.ClrExceptionErrorDecorator = (_, error, exception) =>
            {
                decoratorCalls++;
                decorated = exception;
                error.Set("code", "MODULE_LOAD_FAILED");
            };
        });
        var import = engine.Modules.StartImport("./module.js");

        loader.Completion!.SetError(original);
        engine.Tasks.ProcessTasks();

        decorated.Should().BeSameAs(original);
        decoratorCalls.Should().Be(1);
        import.Error!.Get("message").AsString().Should().Be("Could not load module.");
        import.Error.Get("code").AsString().Should().Be("MODULE_LOAD_FAILED");
    }

    [Test]
    public async Task FaultedTasksAreGenericAndRetainTheOriginal()
    {
        var original = new HostFailure();
        var engine = new Engine(options => options.UseModules(new FaultedTaskLoader(original)));

        var rejection = await Invoking(() => engine.Modules.ImportAsync("./module.js"))
            .Should().ThrowAsync<PromiseRejectedException>();

        rejection.Which.RejectedValue.Get("message").AsString().Should().Be("Could not load module.");
        JintException.TryGetClrException(rejection.Which, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(original);
    }

    [Test]
    public void OrdinaryLoaderCancellationIsSanitizedWhileHostCancellationRemainsControlFlow()
    {
        var canceled = new Engine(options => options.UseModules(new CanceledTaskLoader()));

        var canceledImport = canceled.Modules.StartImport("./module.js");
        canceled.Tasks.ProcessTasks();
        canceledImport.Error!.Get("message").AsString().Should().Be("Could not load module.");

        var faultedCancellation = new Engine(options =>
            options.UseModules(new FaultedTaskLoader(new OperationCanceledException(Secret))));
        var faultedImport = faultedCancellation.Modules.StartImport("./module.js");
        faultedCancellation.Tasks.ProcessTasks();
        faultedImport.Error!.Get("message").AsString().Should().Be("Could not load module.");

        var loader = new DeferredLoader();
        var explicitCancellation = new Engine(options => options.UseModules(loader));
        var explicitImport = explicitCancellation.Modules.StartImport("./module.js");
        var transportCancellation = new OperationCanceledException(Secret);
        loader.Completion!.SetError(transportCancellation);
        explicitCancellation.Tasks.ProcessTasks();
        explicitImport.Error!.Get("message").AsString().Should().Be("Could not load module.");
        var rejection = Invoking(() => explicitImport.GetResult()).Should().Throw<PromiseRejectedException>().Which;
        JintException.TryGetClrException(rejection, out var original).Should().BeTrue();
        original.Should().BeSameAs(transportCancellation);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var hostCanceled = new Engine(options =>
        {
            options.ObserveCancellation(cancellation.Token);
            options.UseModules(new FaultedTaskLoader(new OperationCanceledException(cancellation.Token)));
        });
        Invoking(() => hostCanceled.Modules.StartImport("./module.js"))
            .Should().Throw<OperationCanceledException>();
    }

    [Test]
    public void SynchronousLoaderFailuresAreGenericToDynamicImportAndOriginalToHostImport()
    {
        var original = new HostFailure();
        var loader = new ThrowingSynchronousLoader(original);
        var decoratorCalls = 0;
        var engine = new Engine(options =>
        {
            options.UseModules(loader);
            options.Interop.ClrExceptionErrorDecorator = (_, _, _) => decoratorCalls++;
        });

        var operation = engine.Modules.StartImport("https://user:token@internal.example/module.js");
        engine.Tasks.ProcessTasks();

        operation.Error!.Get("message").AsString().Should().Be("Could not load module.");
        var rejection = Invoking(() => operation.GetResult()).Should().Throw<PromiseRejectedException>().Which;
        JintException.TryGetClrException(rejection, out var clrException).Should().BeTrue();
        clrException.Should().BeSameAs(original);
        decoratorCalls.Should().Be(1);

        var synchronous = Invoking(() => new Engine(options => options.UseModules(loader)).Modules.Import("./module.js"))
            .Should().Throw<JavaScriptException>().Which;
        synchronous.Message.Should().Be("Could not load module.");
        JintException.TryGetClrException(synchronous, out var synchronousClrException).Should().BeTrue();
        synchronousClrException.Should().BeSameAs(original);
    }

    [Test]
    public void ReimplementedModuleLoaderCannotBypassTheDisclosurePolicy()
    {
        var engine = new Engine(options => options.UseModules(new ReimplementedModuleLoader()));

        var import = engine.Modules.StartImport("./module.js");
        engine.Tasks.ProcessTasks();

        import.Error!.Get("message").AsString().Should().Be("Could not load module.");
        import.Error.Get("message").AsString().Should().NotContain(Secret);
    }

    [Test]
    public void BlockingImportDoesNotRethrowAnUnprocessedLoaderError()
    {
        var decoratorCalls = 0;
        var engine = new Engine(options =>
        {
            options.UseModules(new ReimplementedModuleLoader());
            options.Interop.ClrExceptionErrorDecorator = (_, _, _) => decoratorCalls++;
        });

        var exception = Invoking(() => engine.Modules.Import("./module.js"))
            .Should().Throw<JavaScriptException>().Which;

        exception.Message.Should().Be("Could not load module.");
        exception.Message.Should().NotContain(Secret);
        decoratorCalls.Should().Be(1);
        JintException.TryGetClrException(exception, out var original).Should().BeTrue();
        original.Should().BeOfType<JavaScriptException>().Which.Message.Should().Be(Secret);
    }

    [Test]
    public void ModulePolicyProvenanceIsSpecificToTheActiveEngineAndConfiguration()
    {
        var trustedLoader = new DeferredLoader();
        var trusted = new Engine(options =>
            options.UseModules(trustedLoader).ExposeDetailedErrors());
        var trustedImport = trusted.Modules.StartImport("./trusted.js");
        trustedLoader.Completion!.SetError(new HostFailure());
        trusted.Tasks.ProcessTasks();
        trustedImport.Error!.Get("message").AsString().Should().Be(Secret);

        var safeDecoratorCalls = 0;
        var safeLoader = new DeferredLoader();
        var safe = new Engine(options =>
        {
            options.UseModules(safeLoader);
            options.Interop.ClrExceptionErrorDecorator = (_, _, _) => safeDecoratorCalls++;
        });
        var safeImport = safe.Modules.StartImport("./safe.js");
        safeLoader.Completion!.SetError(new JavaScriptException(trustedImport.Error));
        safe.Tasks.ProcessTasks();

        safeImport.Error!.Get("message").AsString().Should().Be("Could not load module.");
        safeImport.Error.Get("message").AsString().Should().NotContain(Secret);
        safeDecoratorCalls.Should().Be(1);

        // The third engine is the configuration half: an error value a detailed engine produced, handed to
        // an engine configured to redact, is redacted. It is a second engine rather than the same one
        // reconfigured, because an engine's Options are read-only once it has been built from them.
        var detailedLoader = new DeferredLoader();
        var detailed = new Engine(new Options().UseModules(detailedLoader).ExposeDetailedErrors());
        var detailedImport = detailed.Modules.StartImport("./detailed.js");
        detailedLoader.Completion!.SetError(new HostFailure());
        detailed.Tasks.ProcessTasks();
        detailedImport.Error!.Get("message").AsString().Should().Be(Secret);

        var redactingLoader = new DeferredLoader();
        var redacting = new Engine(new Options().UseModules(redactingLoader));
        var redactedImport = redacting.Modules.StartImport("./redacted.js");
        redactingLoader.Completion!.SetError(new JavaScriptException(detailedImport.Error!));
        redacting.Tasks.ProcessTasks();

        redactedImport.Error!.Get("message").AsString().Should().Be("Could not load module.");
        redactedImport.Error.Get("message").AsString().Should().NotContain(Secret);
    }

    [Test]
    public void DebuggerFailureCannotBypassTheDisclosurePolicy()
    {
        var decoratorCalls = 0;
        var loader = new DeferredLoader();
        var engine = new Engine(options =>
        {
            options.UseModules(loader);
            options.Interop.ClrExceptionErrorDecorator = (_, _, _) => decoratorCalls++;
        });
        engine.Debugger.BeforeEvaluate += (_, _) =>
            throw new JavaScriptException(engine.Intrinsics.Error, Secret);
        var import = engine.Modules.StartImport("./module.js");

        loader.Completion!.SetSource("export const value = 1;");
        engine.Tasks.ProcessTasks();

        import.Error!.Get("message").AsString().Should().Be("Could not load module.");
        import.Error.Get("message").AsString().Should().NotContain(Secret);
        decoratorCalls.Should().Be(1);
    }

    [Test]
    public void DetailedResolveFailureStillCrossesTheDecoratorBoundaryOnce()
    {
        var decoratorCalls = 0;
        var engine = new Engine(options =>
        {
            options.UseModules(new ThrowingResolveLoader());
            options.ExposeDetailedErrors();
            options.Interop.ClrExceptionErrorDecorator = (_, _, _) => decoratorCalls++;
        });

        var import = engine.Modules.StartImport("./module.js");
        engine.Tasks.ProcessTasks();

        import.Error!.Get("message").AsString().Should().Be(Secret);
        decoratorCalls.Should().Be(1);
    }

    [Test]
    public void DetailedJavaScriptSetErrorStillCrossesTheDecoratorBoundaryOnce()
    {
        var decoratorCalls = 0;
        var loader = new DeferredLoader();
        var engine = new Engine(options =>
        {
            options.UseModules(loader);
            options.ExposeDetailedErrors();
            options.Interop.ClrExceptionErrorDecorator = (_, _, _) => decoratorCalls++;
        });
        var import = engine.Modules.StartImport("./module.js");

        loader.Completion!.SetError(new JavaScriptException(engine.Intrinsics.TypeError, Secret));
        engine.Tasks.ProcessTasks();

        import.Error!.Get("name").AsString().Should().Be("TypeError");
        import.Error.Get("message").AsString().Should().Be(Secret);
        decoratorCalls.Should().Be(1);
    }

    [Test]
    public void CanceledCompletionDoesNotRetainItsPendingImportGraph()
    {
        var (completion, operation) = CreateCanceledImport();

        for (var i = 0; i < 5 && operation.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        operation.IsAlive.Should().BeFalse();
        GC.KeepAlive(completion);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (ModuleLoadCompletion Completion, WeakReference Operation) CreateCanceledImport()
    {
        var loader = new DeferredLoader();
        var engine = new Engine(options => options.UseModules(loader));
        var operation = engine.Modules.StartImport("./module.js");
        var completion = loader.Completion!;

        completion.SetError(new OperationCanceledException("canceled"));
        engine.Tasks.ProcessTasks();
        operation.IsCompleted.Should().BeTrue();

        return (completion, new WeakReference(operation));
    }

    [Test]
    public void DetailedDevelopmentOptInRestoresModuleFailureMessages()
    {
        var loader = new DeferredLoader();
        var engine = new Engine(options => options.UseModules(loader).ExposeDetailedErrors());
        var import = engine.Modules.StartImport("./module.js");

        loader.Completion!.SetError(new HostFailure());
        engine.Tasks.ProcessTasks();

        import.Error!.Get("message").AsString().Should().Be(Secret);
    }
}
