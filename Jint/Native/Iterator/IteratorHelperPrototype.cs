using Jint.Runtime;
using Jint.Runtime.Descriptors;

namespace Jint.Native.Iterator;

/// <summary>
/// https://tc39.es/ecma262/#sec-%iteratorhelperprototype%-object
/// The %IteratorHelperPrototype% object is the prototype of iterator helper objects.
/// </summary>
[JsObject(UseShape = true)]
internal sealed partial class IteratorHelperPrototype : Prototype
{
    /// <summary>
    /// https://tc39.es/ecma262/#sec-%iteratorhelperprototype%-%symbol.tostringtag%
    /// A data property, so it shadows the accessor pair %Iterator.prototype% carries.
    /// </summary>
    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)] private static readonly JsString IteratorHelperToStringTag = new("Iterator Helper");

    private readonly IteratorPrototype _iteratorPrototype;

    internal IteratorHelperPrototype(
        Engine engine,
        Realm realm,
        IteratorPrototype iteratorPrototype) : base(engine, realm)
    {
        _iteratorPrototype = iteratorPrototype;
        _prototype = iteratorPrototype;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-%iteratorhelperprototype%.next
    /// </summary>
    [JsFunction]
    private JsValue Next(JsValue thisObject)
    {
        // Helpers can be chained to any depth, and the method this calls may be that of another one.
        _engine._stackGuard.EnsureNativeStackHeadroom();

        // 1. Return ? GeneratorResume(this value, undefined, "Iterator Helper").
        if (thisObject is IteratorHelper helper)
        {
            return helper.Next(_realm);
        }

        if (thisObject is ConcatIterator concatIterator)
        {
            return concatIterator.Next(_realm);
        }

        if (thisObject is ZipIterator zipIterator)
        {
            return zipIterator.Next(_realm);
        }

        Throw.TypeError(_realm, "Method Iterator Helper.prototype.next called on incompatible receiver");
        return Undefined;
    }

    /// <summary>
    /// https://tc39.es/ecma262/#sec-%iteratorhelperprototype%.return
    /// </summary>
    [JsFunction]
    private JsValue Return(JsValue thisObject)
    {
        // Helpers can be chained to any depth, and the method this calls may be that of another one.
        _engine._stackGuard.EnsureNativeStackHeadroom();

        // 1. Let O be this value.
        // 2. Perform ? RequireInternalSlot(O, [[UnderlyingIterator]]).
        if (thisObject is IteratorHelper helper)
        {
            return helper.Return(_realm);
        }

        if (thisObject is ConcatIterator concatIterator)
        {
            return concatIterator.Return(_realm);
        }

        if (thisObject is ZipIterator zipIterator)
        {
            return zipIterator.Return(_realm);
        }

        Throw.TypeError(_realm, "Method Iterator Helper.prototype.return called on incompatible receiver");
        return Undefined;
    }
}
