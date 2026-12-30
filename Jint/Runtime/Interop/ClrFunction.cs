using System.Runtime.CompilerServices;
using Jint.Native;
using Jint.Native.Function;
using Jint.Runtime.Descriptors;

namespace Jint.Runtime.Interop;

/// <summary>
/// Wraps a CLR method into a JS function.
/// </summary>
public sealed class ClrFunction : Function, IEquatable<ClrFunction>
{
    internal readonly JsCallDelegate _func;
    private readonly bool _bubbleExceptions;

    /// <summary>
    /// Whether the steps are Jint's own (<see cref="CreateBuiltIn(Engine, string, JsCallDelegate, int, PropertyFlag)"/>)
    /// rather than code of the host.
    /// </summary>
    private bool _isBuiltIn;

    public ClrFunction(
        Engine engine,
        string name,
        JsCallDelegate func,
        int length = 0,
        PropertyFlag lengthFlags = PropertyFlag.AllForbidden)
        : base(engine, engine.Realm, JsString.CachedCreate(name))
    {
        _func = func;

        _prototype = engine._originalIntrinsics.Function.PrototypeObject;

        _length = lengthFlags == PropertyFlag.AllForbidden
            ? PropertyDescriptor.AllForbiddenDescriptor.ForNumber(length)
            : new PropertyDescriptor(JsNumber.Create(length), lengthFlags);

        _bubbleExceptions = ClrExceptionsBubble(engine);
    }

    /// <summary>
    /// Creates a function pinned to <paramref name="realm"/> rather than to whichever realm happens to be
    /// active. The public constructor above reads <c>engine.Realm</c> at call time and anchors the function
    /// to the engine's original intrinsics, which is right for a host wiring a function up front but wrong
    /// for one created lazily: a shared-shape prototype can materialize a member while another realm is
    /// running (from a ShadowRealm callback, say), and the function must still belong to the realm that owns
    /// the object it came from.
    /// </summary>
    internal ClrFunction(
        Engine engine,
        Realm realm,
        string name,
        JsCallDelegate func,
        int length,
        PropertyFlag lengthFlags = PropertyFlag.AllForbidden)
        : base(engine, realm, JsString.CachedCreate(name))
    {
        _func = func;

        _prototype = realm.Intrinsics.Function.PrototypeObject;

        _length = lengthFlags == PropertyFlag.AllForbidden
            ? PropertyDescriptor.AllForbiddenDescriptor.ForNumber(length)
            : new PropertyDescriptor(JsNumber.Create(length), lengthFlags);

        _bubbleExceptions = ClrExceptionsBubble(engine);
    }

    /// <summary>
    /// Creates a built-in function (https://tc39.es/ecma262/#sec-built-in-function-objects): one whose steps are Jint's
    /// own. An error it raises without an engine, the TypeError of ToNumber(Symbol()) for one, is then the script's, message
    /// included. A function that runs code of the host (a delegate, a method, a member) comes from a constructor
    /// instead, and such an error is redacted like any other exception of the host.
    /// </summary>
    internal static ClrFunction CreateBuiltIn(
        Engine engine,
        string name,
        JsCallDelegate func,
        int length = 0,
        PropertyFlag lengthFlags = PropertyFlag.AllForbidden)
        => new(engine, name, func, length, lengthFlags) { _isBuiltIn = true };

    /// <summary>
    /// <see cref="CreateBuiltIn(Engine, string, JsCallDelegate, int, PropertyFlag)"/>, pinned to <paramref name="realm"/>.
    /// </summary>
    internal static ClrFunction CreateBuiltIn(
        Engine engine,
        Realm realm,
        string name,
        JsCallDelegate func,
        int length,
        PropertyFlag lengthFlags = PropertyFlag.AllForbidden)
        => new(engine, realm, name, func, length, lengthFlags) { _isBuiltIn = true };

    protected internal override JsValue Call(JsValue thisObject, JsCallArguments arguments)
    {
        _engine._stackGuard.EnsureNativeStackHeadroom();
        return _bubbleExceptions ? _func(thisObject, arguments) : CallSlow(thisObject, arguments);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private JsValue CallSlow(JsValue thisObject, JsCallArguments arguments)
    {
        Exception? thrown = null;
        try
        {
            return _func(thisObject, arguments);
        }
        catch (Exception e) when (e is not JavaScriptException
                                  && !(_isBuiltIn && ThrowCompletion.Is(e))
                                  && HostException.MayReachScript(_engine, e)
                                  && ExceptionFilter.Keep(e, ref thrown))
        {
            Throw.FromHost(_engine, thrown);
            return Undefined;
        }
    }

    public override bool Equals(JsValue? other) => Equals(other as ClrFunction);

    public override bool Equals(object? obj) => Equals(obj as ClrFunction);

    public bool Equals(ClrFunction? other)
    {
        if (ReferenceEquals(null, other))
        {
            return false;
        }

        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (_func == other._func)
        {
            return true;
        }

        return false;
    }

    public override int GetHashCode() => _func.GetHashCode();
}
