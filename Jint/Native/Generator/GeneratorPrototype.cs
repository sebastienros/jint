using Jint.Native.Iterator;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Generator;

/// <summary>
/// https://tc39.es/ecma262/#sec-generator-objects
/// </summary>
[JsObject]
internal sealed partial class GeneratorPrototype : BuiltinShapeObject
{
    private readonly Realm _realm;

    [JsProperty(Name = "constructor", Flags = PropertyFlag.Configurable)]
    private readonly GeneratorFunctionPrototype _constructor;

    /// <summary>
    /// The built-in <c>next</c> of this prototype, whatever a script has put in its place since. <see langword="null"/>
    /// until the prototype has its properties, and so until something has read a <c>next</c> off it.
    /// </summary>
    internal Function.Function? _originalNextFunction;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString GeneratorToStringTag = new("Generator");

    internal GeneratorPrototype(
        Engine engine,
        Realm realm,
        GeneratorFunctionPrototype constructor,
        IteratorPrototype iteratorPrototype) : base(engine)
    {
        _realm = realm;
        _constructor = constructor;
        _prototype = iteratorPrototype;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-generator.prototype.next
    /// </summary>
    [JsFunction(CaptureField = nameof(_originalNextFunction))]
    private ObjectInstance Next(JsValue thisObject, JsValue value)
    {
        var g = AssertGeneratorInstance(thisObject);
        return g.GeneratorResume(value, null).ToResult(_engine);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-generator.prototype.return
    /// </summary>
    [JsFunction]
    private ObjectInstance Return(JsValue thisObject, JsValue value)
    {
        var g = AssertGeneratorInstance(thisObject);
        var C = new Completion(CompletionType.Return, value, null!);
        return g.GeneratorResumeAbrupt(in C, null).ToResult(_engine);
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-generator.prototype.throw
    /// </summary>
    [JsFunction]
    private ObjectInstance Throw(JsValue thisObject, JsValue exception)
    {
        var g = AssertGeneratorInstance(thisObject);
        var C = new Completion(CompletionType.Throw, exception, null!);
        return g.GeneratorResumeAbrupt(in C, null).ToResult(_engine);
    }

    private GeneratorInstance AssertGeneratorInstance(JsValue thisObj)
    {
        var generatorInstance = thisObj as GeneratorInstance;
        if (generatorInstance is null)
        {
            Runtime.Throw.TypeError(_realm, "object must be a Generator instance");
        }

        return generatorInstance;
    }
}
