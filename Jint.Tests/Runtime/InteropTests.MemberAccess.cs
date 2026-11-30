using System.Collections;
using System.Diagnostics.CodeAnalysis;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using Jint.Tests.Runtime.Domain;

namespace Jint.Tests.Runtime;

public partial class InteropTests
{
    [Fact]
    public void ShouldHideSpecificMembers()
    {
        var engine = new Engine(options => options.SetMemberAccessor((e, target, member) =>
        {
            if (target is HiddenMembers)
            {
                if (member == nameof(HiddenMembers.Member2) || member == nameof(HiddenMembers.Method2))
                {
                    return JsValue.Undefined;
                }
            }

            return null;
        }));

        engine.SetValue("m", new HiddenMembers());

        engine.Evaluate("m.Member1").ToString().Should().Be("Member1");
        engine.Evaluate("m.Member2").ToString().Should().Be("undefined");
        engine.Evaluate("m.Method1()").ToString().Should().Be("Method1");
        // check the method itself, not its invokation as it would mean invoking "undefined"
        engine.Evaluate("m.Method2").ToString().Should().Be("undefined");
    }

    [Fact]
    public void ShouldOverrideMembers()
    {
        var engine = new Engine(options => options.SetMemberAccessor((e, target, member) =>
        {
            if (target is HiddenMembers && member == nameof(HiddenMembers.Member1))
            {
                return "Orange";
            }

            return null;
        }));

        engine.SetValue("m", new HiddenMembers());

        engine.Evaluate("m.Member1").ToString().Should().Be("Orange");
    }

    [Fact]
    public void ShouldBeAbleToFilterMembers()
    {
        var engine = new Engine(options => options
            .SetTypeResolver(new TypeResolver
            {
                MemberFilter = member => !Attribute.IsDefined(member, typeof(ObsoleteAttribute))
            })
        );

        engine.SetValue("m", new HiddenMembers());

        engine.Evaluate("m.Field1").IsUndefined().Should().BeTrue();
        engine.Evaluate("m.Member1").IsUndefined().Should().BeTrue();
        engine.Evaluate("m.Method1").IsUndefined().Should().BeTrue();

        engine.Evaluate("m.Field2").IsString().Should().BeTrue();
        engine.Evaluate("m.Member2").IsString().Should().BeTrue();
        engine.Evaluate("m.Method2()").IsString().Should().BeTrue();

        // we forbid GetType by default
        engine.Evaluate("m.GetType").IsUndefined().Should().BeTrue();
    }

    [Fact]
    public void ShouldBeAbleToFilterConstructors()
    {
        var engine = new Engine(options => options
            .SetTypeResolver(new TypeResolver
            {
                MemberFilter = member => member is System.Reflection.ConstructorInfo ci && ci.GetParameters().Length == 0
            })
        );

        engine.SetValue("HiddenMembers", TypeReference.CreateTypeReference<HiddenMembers>(engine));
        engine.Evaluate("new HiddenMembers()").Should().BeAssignableTo<ObjectInstance>();

        var act = () => engine.Evaluate("new HiddenMembers('/etc/passwd')");
        act.Should().Throw<JavaScriptException>().WithMessage("Could not resolve a constructor*");
    }

    [Fact]
    public void ShouldBeAbleToExposeGetType()
    {
        var engine = new Engine(options =>
        {
            options.Interop.AllowGetType = true;
            options.Interop.AllowSystemReflection = true;
        });
        engine.SetValue("m", new HiddenMembers());
        engine.Evaluate("m.GetType").IsCallable.Should().BeTrue();

        // reflection could bypass some safeguards
        engine.Evaluate("m.GetType().GetMethod('Method1').Invoke(m, [])").AsString().Should().Be("Method1");
    }

    [Fact]
    public void ShouldBeAbleToVaryGetTypeConfigurationBetweenEngines()
    {
        static string TestAllowGetTypeOption(bool allowGetType)
        {
            var uri = new Uri("https://github.com/sebastienros/jint");
            const string Input = nameof(uri) + ".GetType();";

            using var engine = new Engine(options => options.Interop.AllowGetType = allowGetType);
            engine.SetValue(nameof(uri), JsValue.FromObject(engine, uri));
            var result = engine.Evaluate(Input).ToString();
            return result;
        }

        TestAllowGetTypeOption(allowGetType: true).Should().Be("System.Uri");

        var ex = Invoking(() => TestAllowGetTypeOption(allowGetType: false)).Should().ThrowExactly<JavaScriptException>().Which;
        ex.Message.Should().Be("Property 'GetType' of object is not a function");
    }

    [Fact]
    public void ShouldProtectFromReflectionServiceUsage()
    {
        var engine = new Engine();
        engine.SetValue("m", new HiddenMembers());

        // we can get a type reference if it's exposed via property, bypassing GetType
        var type = engine.Evaluate("m.Type");
        type.Should().BeOfType<ObjectWrapper>();

        var ex = Invoking(() => engine.Evaluate("m.Type.Module.GetType().Module.GetType('System.DateTime')")).Should().ThrowExactly<InvalidOperationException>().Which;
        ex.Message.Should().Be("Cannot access System.Reflection namespace, check Engine's interop options");
    }

    // A projected System.Type let script call Type.InvokeMember to invoke arbitrary CLR members by reflection,
    // defeating AllowGetType and AllowSystemReflection. Type.InvokeMember returns the call's result directly, so
    // unlike a returned MethodInfo or Assembly it never trips the System.Reflection converter guard. The Type
    // still crosses (reading its benign members is supported); the invocation surface is what must be hidden.
    [Fact]
    public void ProjectedTypeCannotCallReflectionInvocationMembers()
    {
        var engine = new Engine();
        engine.SetValue("m", new HiddenMembers());

        engine.Evaluate("typeof m.Type.InvokeMember").Should().Be("undefined");
        Invoking(() => engine.Evaluate("m.Type.InvokeMember('Method2', 0x100, null, m, [])"))
            .Should().ThrowExactly<JavaScriptException>();
    }

    // Defense in depth: when the host allows type discovery (AllowGetType) but not reflection, a Type still
    // crosses so script can handle Type objects, but Type.InvokeMember - the invocation surface - stays hidden.
    [Fact]
    public void ProjectedTypeExposesDataButNotInvocationWhenOnlyTypeDiscoveryIsAllowed()
    {
        var engine = new Engine(options => options.Interop.AllowGetType = true);
        engine.SetValue("m", new HiddenMembers());

        engine.Evaluate("m.Type.Name").Should().Be(nameof(HiddenMembers));
        engine.Evaluate("typeof m.Type.InvokeMember").Should().Be("undefined");
    }

    // The guard is opt-in reversible: enabling reflection restores the invocation surface.
    [Fact]
    public void ProjectedTypeInvocationIsRestoredWhenReflectionIsExplicitlyEnabled()
    {
        var engine = new Engine(options =>
        {
            options.Interop.AllowGetType = true;
            options.Interop.AllowSystemReflection = true;
        });
        engine.SetValue("m", new HiddenMembers());

        engine.Evaluate("typeof m.Type.InvokeMember").Should().Be("function");
    }

    [Fact]
    public void TypeReferenceShouldUseTypeResolverConfiguration()
    {
        var engine = new Engine(options =>
        {
            options.SetTypeResolver(new TypeResolver
            {
                MemberFilter = member => !Attribute.IsDefined(member, typeof(ObsoleteAttribute))
            });
        });
        engine.SetValue("EchoService", TypeReference.CreateTypeReference(engine, typeof(EchoService)));
        engine.Evaluate("EchoService.Echo('anyone there')").AsString().Should().Be("anyone there");
        engine.Evaluate("EchoService.echo('anyone there')").AsString().Should().Be("anyone there");
        engine.Evaluate("EchoService.ECHO").IsUndefined().Should().BeTrue();

        engine.Evaluate("EchoService.Hidden").IsUndefined().Should().BeTrue();
    }

    [Fact]
    public void CustomDictionaryPropertyAccessTests()
    {
        var engine = new Engine(options =>
        {
            options.AllowClr();
        });

        var dc = new CustomDictionary<float>();
        dc["a"] = 1;

        engine.SetValue("dc", dc);

        engine.Evaluate("dc.a").Should().Be(1);
        engine.Evaluate("dc['a']").Should().Be(1);
        engine.Evaluate("dc.Add").Should().NotBe(JsValue.Undefined);
        engine.Evaluate("dc.Add").Should().NotBe(0);
        engine.Evaluate("dc.b").Should().BeUndefined();

        engine.Execute("dc.b = 5");
        engine.Execute("dc.Add('c', 10)");
        engine.Evaluate("dc.b").Should().Be(5);
        engine.Evaluate("dc.c").Should().Be(10);
    }

    [Fact]
    public void CanAccessBaseClassStaticFields()
    {
        var engine = new Engine(options =>
        {
            options.AllowClr();
        });

        engine.SetValue("B", TypeReference.CreateTypeReference(engine, typeof(InheritingFromClassWithStatics)));
        engine.Evaluate("B.a").AsNumber().Should().Be(42);
        engine.Evaluate("B.a = 24; B.a").AsNumber().Should().Be(24);
    }

    private class BaseClassWithStatics
    {
#pragma warning disable CS0414 // Field is assigned but its value is never used
        public static int a = 42;
#pragma warning restore CS0414 // Field is assigned but its value is never used
    }

    private class InheritingFromClassWithStatics : BaseClassWithStatics
    {
    }

    private static class EchoService
    {
        public static string Echo(string message) => message;

        [Obsolete]
        public static string Hidden(string message) => message;
    }

    private class CustomDictionary<TValue> : IDictionary<string, TValue>
    {
        readonly Dictionary<string, TValue> _dictionary = new Dictionary<string, TValue>();

        public TValue this[string key]
        {
            get
            {
                if (TryGetValue(key, out var val)) return val;

                // Normally, dictionary Item accessor throws an error when key does not exist
                // But this is a custom implementation
                return default;
            }
            set
            {
                _dictionary[key] = value;
            }
        }

        public ICollection<string> Keys => _dictionary.Keys;
        public ICollection<TValue> Values => _dictionary.Values;
        public int Count => _dictionary.Count;
        public bool IsReadOnly => false;
        public void Add(string key, TValue value) => _dictionary.Add(key, value);
        public void Add(KeyValuePair<string, TValue> item) => _dictionary.Add(item.Key, item.Value);
        public void Clear() => _dictionary.Clear();
        public bool Contains(KeyValuePair<string, TValue> item) => _dictionary.ContainsKey(item.Key);
        public bool ContainsKey(string key) => _dictionary.ContainsKey(key);
        public void CopyTo(KeyValuePair<string, TValue>[] array, int arrayIndex) => throw new NotImplementedException();
        public IEnumerator<KeyValuePair<string, TValue>> GetEnumerator() => _dictionary.GetEnumerator();
        public bool Remove(string key) => _dictionary.Remove(key);
        public bool Remove(KeyValuePair<string, TValue> item) => _dictionary.Remove(item.Key);
        public bool TryGetValue(string key, [MaybeNullWhen(false)] out TValue value) => _dictionary.TryGetValue(key, out value);
        IEnumerator IEnumerable.GetEnumerator() => _dictionary.GetEnumerator();
    }

    public class ClassWithData
    {
        public int Age => 42;

        public DataType Data { get; set; }

        public class DataType
        {
            public string Value { get; set; }
        }
    }

    [Fact]
    public void NewTypedObjectFromUntypedInitializerShouldBeMapped()
    {
        var engine = new Engine();

        engine.SetValue("obj", new ClassWithData());
        engine.Execute("obj.Data = { Value: '123' };");
        var obj = engine.Evaluate("obj").ToObject() as ClassWithData;

        (obj?.Data.Value).Should().Be("123");
    }

    [Fact]
    public void CanConfigureStrictAccess()
    {
        var engine = new Engine();

        engine.SetValue("obj", new ClassWithData());
        engine.Evaluate("obj.Age").AsNumber().Should().Be(42);
        engine.Evaluate("obj.AgeMissing").Should().BeUndefined();

        engine = new Engine(options =>
        {
            options.Interop.ThrowOnUnresolvedMember = true;
        });

        engine.SetValue("obj", new ClassWithData());
        engine.Evaluate("obj.Age").AsNumber().Should().Be(42);

        engine.Invoking(e => e.Evaluate("obj.AgeMissing")).Should().Throw<MissingMemberException>();
    }

    private class ClassWithToString
    {
        public override string ToString() => "Test";
    }

    private class ClassWithCustomValueOf
    {
        public int ValueOf() => 42;
        public override string ToString() => "Custom";
    }

    [Fact]
    public void ImplicitStringCoercionShouldNotThrowForMissingValueOf()
    {
        // default settings — works as before via NullAccessor + prototype fallback
        var engine = new Engine();
        engine.SetValue("obj", new ClassWithToString());
        engine.Evaluate("'prefix' + obj").AsString().Should().Be("prefixTest");

        // bug regression — strict access must NOT block the implicit coercion
        engine = new Engine(options => options.Interop.ThrowOnUnresolvedMember = true);
        engine.SetValue("obj", new ClassWithToString());
        engine.Evaluate("'prefix' + obj").AsString().Should().Be("prefixTest");

        // valueOf via prototype returns the wrapper itself (Object.prototype.valueOf)
        var wrapped = engine.Evaluate("obj");
        engine.Evaluate("obj.valueOf()").Should().Be(wrapped);

        // strict access still throws for genuinely missing members
        engine.Invoking(e => e.Evaluate("obj.AgeMissing")).Should().Throw<MissingMemberException>();
    }

    [Fact]
    public void NumericCoercionFallsBackToToStringWithStrictAccess()
    {
        // Number(obj): valueOf -> proto returns wrapper (not primitive) -> toString -> CLR ToString -> "Test" -> NaN
        var engine = new Engine(options => options.Interop.ThrowOnUnresolvedMember = true);
        engine.SetValue("obj", new ClassWithToString());
        engine.Evaluate("Number(obj)").AsNumber().Should().Be(double.NaN);
    }

    [Fact]
    public void CustomValueOfStillUsedWithStrictAccess()
    {
        // CLR ValueOf() resolves via case-insensitive first-char match — must take precedence over prototype's valueOf
        var engine = new Engine(options => options.Interop.ThrowOnUnresolvedMember = true);
        engine.SetValue("obj", new ClassWithCustomValueOf());
        engine.Evaluate("'x' + obj").AsString().Should().Be("x42");
        engine.Evaluate("Number(obj)").AsNumber().Should().Be(42);
    }

    [Fact]
    public void StrictAccessStillThrowsForMissingWrites()
    {
        // Set policy unchanged: writing to an unknown member with strict mode throws
        var engine = new Engine(options => options.Interop.ThrowOnUnresolvedMember = true);
        engine.SetValue("obj", new ClassWithToString());
        engine.Invoking(e => e.Evaluate("obj.NewProperty = 5")).Should().Throw<MissingMemberException>();
    }

    [Fact]
    public void StrictAccessReturnsUndefinedForMissingDictionaryKey()
    {
        // dictionaries are key-value stores — missing keys return undefined even with strict access,
        // matching ordinary JS object semantics (regression test for #2445)
        var engine = new Engine(options => options.Interop.ThrowOnUnresolvedMember = true);
        engine.SetValue("dict", new Dictionary<string, string> { ["Foo"] = "bar" });

        engine.Evaluate("dict['Foo']").AsString().Should().Be("bar");
        engine.Evaluate("dict['Missing']").Should().BeUndefined();

        // real CLR members on the dictionary still resolve
        engine.Evaluate("dict.Count").AsNumber().Should().Be(1);
    }

    [Fact]
    public void StrictAccessReturnsUndefinedForMissingNonGenericDictionaryKey()
    {
        // covers the IsDictionary && !IsStringKeyedGenericDictionary branch (Hashtable etc.)
        var engine = new Engine(options => options.Interop.ThrowOnUnresolvedMember = true);
        var hashtable = new Hashtable { ["Foo"] = "bar" };
        engine.SetValue("dict", hashtable);

        engine.Evaluate("dict['Foo']").AsString().Should().Be("bar");
        engine.Evaluate("dict['Missing']").Should().BeUndefined();
    }

    [Fact]
    public void StrictAccessReturnsUndefinedForMissingReadOnlyDictionaryKey()
    {
        // IReadOnlyDictionary<string, T> goes through the same string-keyed-generic path
        var engine = new Engine(options => options.Interop.ThrowOnUnresolvedMember = true);
        IReadOnlyDictionary<string, int> dict = new Dictionary<string, int> { ["answer"] = 42 };
        engine.SetValue("dict", dict);

        engine.Evaluate("dict['answer']").AsNumber().Should().Be(42);
        engine.Evaluate("dict['missing']").Should().BeUndefined();
    }

    public class ClassWithPropertyToHide
    {
        public int x { get; set; } = 2;
        public int y { get; set; } = 3;
    }

    public class ClassThatHidesProperty : ClassWithPropertyToHide
    {
        public new bool x { get; set; } = true;
    }

    [Fact]
    public void ShouldRespectExplicitHiding()
    {
        var engine = new Engine();

        engine.SetValue("obj", new ClassThatHidesProperty());
        engine.Evaluate("obj.x").AsBoolean().Should().BeTrue();
        engine.Evaluate("obj.y").AsNumber().Should().Be(3);
    }

    [Fact]
    public void ShouldSkipEnumIndexerWhenNoMatch()
    {
        var engine = new Engine();
        engine.SetValue("obj", new ObjectWithEnumIndexer());
        engine.Evaluate("obj.Foo()").AsString().Should().Be("Foo called");
    }

    private class ObjectWithEnumIndexer
    {
        public string this[TestEnumInt32 key]
        {
            get => "";
            set { }
        }

        public string Foo() => "Foo called";
    }
}
