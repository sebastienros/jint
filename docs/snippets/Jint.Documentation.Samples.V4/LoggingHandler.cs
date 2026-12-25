using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Interop;

namespace Documentation.Samples.V4;

#region docs:v4-proxy-handler

public sealed class LoggingHandler : ProxyHandler
{
    public override JsValue? Get(ObjectInstance target, JsValue property, JsValue receiver)
    {
        Console.WriteLine($"get {property}");
        return null; // continue with the target
    }
}

#endregion
