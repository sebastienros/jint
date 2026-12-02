using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;

namespace Jint.Tests.PublicInterface;

/// <summary>
/// The runtime handles - <see cref="RuntimeTypeHandle"/>, <see cref="RuntimeMethodHandle"/>,
/// <see cref="RuntimeFieldHandle"/> and <see cref="ModuleHandle"/> - are the reflection API under another name, but
/// live in namespace <c>System</c>. While <c>Interop.AllowSystemReflection</c> is off, a projected
/// <see cref="Type"/> hides the members that hand one out or resolve one, a handle a host member returns is refused
/// the way a <c>MethodInfo</c> is, and that refusal is a <c>TypeError</c> script and host can both catch.
/// </summary>
public class ReflectionHandleExposureTests
{
    private const string RefusalMessage = "Cannot access System.Reflection namespace, check Engine's interop options";

    private static readonly string[] HandleShapedTypeMembers =
    [
        "TypeHandle",
        "get_TypeHandle",
        "GetTypeHandle",
        "GetTypeFromHandle",
        "GetTypeFromProgID",
        "GetTypeFromCLSID",
    ];

    private static IEnumerable<Options> ReflectionOffConfigurations()
    {
        yield return new Options();
        yield return new Options { Interop = { AllowGetType = true } };
    }

    [Fact]
    public void AProjectedTypeHidesItsHandleShapedMembersWhileReflectionIsOff()
    {
        foreach (var options in ReflectionOffConfigurations())
        {
            var engine = new Engine(options);
            engine.SetValue("holder", new ClrTypeHolder());

            // the benign surface still reads
            engine.Evaluate("holder.Denied.Name").Should().Be(nameof(Environment));

            foreach (var member in HandleShapedTypeMembers)
            {
                engine.Evaluate($"typeof holder.Denied.{member}").Should().Be("undefined", member);
            }
        }
    }

    [Fact]
    public void ATypeReferenceToSystemTypeHidesTheHandleStaticsWhileReflectionIsOff()
    {
        var engine = new Engine();
        engine.SetValue("SystemType", TypeReference.CreateTypeReference(engine, typeof(Type)));

        foreach (var member in new[] { "GetTypeHandle", "GetTypeFromHandle", "GetTypeFromProgID", "GetTypeFromCLSID" })
        {
            engine.Evaluate($"typeof SystemType.{member}").Should().Be("undefined", member);
        }
    }

    [Theory]
    [InlineData(nameof(HandleSource.TypeHandle))]
    [InlineData(nameof(HandleSource.MethodHandle))]
    [InlineData(nameof(HandleSource.FieldHandle))]
    [InlineData(nameof(HandleSource.ModuleHandle))]
    [InlineData(nameof(HandleSource.BoxedTypeHandle))]
    [InlineData(nameof(HandleSource.HandleArray) + "[0]")]
    [InlineData(nameof(HandleSource.HandleList) + "[0]")]
    [InlineData(nameof(HandleSource.Methods) + "[0]")]
    public void AHandleAHostMemberReturnsIsRefusedWithATypeErrorScriptCanCatch(string member)
    {
        var engine = new Engine();
        engine.SetValue("source", new HandleSource());

        var caught = engine.Evaluate($$"""
            (() => {
                try {
                    source.{{member}};
                    return 'crossed';
                } catch (e) {
                    return e instanceof TypeError ? e.message : 'not a TypeError';
                }
            })()
            """);
        caught.Should().Be(RefusalMessage);

        var ex = Invoking(() => engine.Evaluate($"source.{member}")).Should().ThrowExactly<JavaScriptException>().Which;
        ex.Message.Should().Be(RefusalMessage);
        ex.Error.AsObject().Get("name").Should().Be("TypeError");
    }

    [Theory]
    [InlineData("f()")]
    [InlineData("byName['ToString']")]
    [InlineData("(() => { for (const m of source.Methods) { return m; } })()")]
    public void AReflectionValueReachedThroughADelegateADictionaryOrIterationIsRefusedWithATypeError(string expression)
    {
        // The lanes with a catch (Exception) nearby: a refactor that wraps one would turn the refusal back into a
        // CLR exception, or hand the value over.
        var engine = new Engine();
        engine.SetValue("source", new HandleSource());
        engine.SetValue("f", new Func<object>(() => typeof(string).TypeHandle));
        engine.SetValue("byName", new Dictionary<string, System.Reflection.MethodInfo>
        {
            ["ToString"] = typeof(object).GetMethod(nameof(ToString)),
        });

        engine.Evaluate($$"""
            (() => {
                try {
                    {{expression}};
                    return 'crossed';
                } catch (e) {
                    return e instanceof TypeError ? e.message : 'not a TypeError';
                }
            })()
            """).Should().Be(RefusalMessage);
    }

    [Fact]
    public void TheRefusalStaysATypeErrorWhenTheHostCatchesClrExceptions()
    {
        var engine = new Engine(options => options.CatchClrExceptions());
        engine.SetValue("source", new HandleSource());

        engine.Evaluate("try { source.TypeHandle; 'crossed' } catch (e) { e instanceof TypeError ? e.message : 'not a TypeError' }")
            .Should().Be(RefusalMessage);
    }

    [Fact]
    public void AProjectedTypeHidesGetTypeArrayWhileGetTypeIsOff()
    {
        // Type.GetTypeArray(object[]) answers the runtime type of each argument, which is what AllowGetType = false
        // denies a script.
        var engine = new Engine();
        engine.SetValue("holder", new ClrTypeHolder());

        engine.Evaluate("typeof holder.Denied.GetTypeArray").Should().Be("undefined");
    }

    [Fact]
    public void AHandleAHostMethodReturnsIsRefused()
    {
        var engine = new Engine();
        engine.SetValue("source", new HandleSource());

        engine.Evaluate("try { source.GetHandle(); 'crossed' } catch (e) { e instanceof TypeError }").Should().Be(true);
    }

    [Fact]
    public void AHandleTheHostSetsDirectlyIsRefusedWithAJavaScriptException()
    {
        foreach (var handle in new object[]
                 {
                     typeof(string).TypeHandle,
                     typeof(object).GetMethod(nameof(ToString)).MethodHandle,
                     typeof(string).GetField(nameof(string.Empty)).FieldHandle,
                     typeof(HandleSource).Module.ModuleHandle,
                 })
        {
            var engine = new Engine();

            Invoking(() => engine.SetValue("handle", handle)).Should().ThrowExactly<JavaScriptException>()
                .Which.Message.Should().Be(RefusalMessage);
            Invoking(() => JsValue.FromObject(engine, handle)).Should().ThrowExactly<JavaScriptException>();
        }
    }

    [Fact]
    public void AReflectionValueRefusalIsCatchableByScript()
    {
        // MethodInfo was refused before handles were; the refusal used to be an InvalidOperationException that no
        // script try/catch and no host catch (JavaScriptException) could see.
        var engine = new Engine();
        engine.SetValue("source", new HandleSource());

        engine.Evaluate("try { source.Method; 'crossed' } catch (e) { e instanceof TypeError }").Should().Be(true);
        Invoking(() => engine.Evaluate("source.Method")).Should().ThrowExactly<JavaScriptException>()
            .Which.Message.Should().Be(RefusalMessage);

        // and the engine runs on
        engine.Evaluate("1 + 1").Should().Be(2);
    }

    [Fact]
    public void HandlesAndTheirMembersAreRestoredWhenReflectionIsExplicitlyEnabled()
    {
        var engine = new Engine(options =>
        {
            options.Interop.AllowGetType = true;
            options.Interop.AllowSystemReflection = true;
        });
        engine.SetValue("holder", new ClrTypeHolder());
        engine.SetValue("source", new HandleSource());
        engine.SetValue("handle", typeof(string).TypeHandle);

        foreach (var member in HandleShapedTypeMembers)
        {
            engine.Evaluate($"typeof holder.Denied.{member}").Should().Be(member == "TypeHandle" ? "object" : "function", member);
        }

        engine.Evaluate("holder.Denied.GetTypeFromHandle(holder.Denied.TypeHandle).Name").Should().Be(nameof(Environment));
        engine.Evaluate("typeof source.ModuleHandle").Should().Be("object");
        engine.Evaluate("typeof handle").Should().Be("object");
    }

    public sealed class ClrTypeHolder
    {
        public Type Denied => typeof(Environment);
    }

    public sealed class HandleSource
    {
        public RuntimeTypeHandle TypeHandle => typeof(string).TypeHandle;

        public RuntimeMethodHandle MethodHandle => typeof(object).GetMethod(nameof(ToString)).MethodHandle;

        public RuntimeFieldHandle FieldHandle => typeof(string).GetField(nameof(string.Empty)).FieldHandle;

        public ModuleHandle ModuleHandle => typeof(HandleSource).Module.ModuleHandle;

        public object BoxedTypeHandle => typeof(string).TypeHandle;

        public RuntimeTypeHandle[] HandleArray => [typeof(string).TypeHandle];

        public List<RuntimeTypeHandle> HandleList => [typeof(string).TypeHandle];

        public List<System.Reflection.MethodInfo> Methods => [typeof(object).GetMethod(nameof(ToString))];

        public System.Reflection.MethodInfo Method => typeof(object).GetMethod(nameof(ToString));

        public object GetHandle() => typeof(string).TypeHandle;
    }
}
