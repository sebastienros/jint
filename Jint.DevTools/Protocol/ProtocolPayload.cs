using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Jint.DevTools.Protocol.Runtime;

namespace Jint.DevTools.Protocol;

/// <summary>
/// Reads a command's <c>params</c> member into the type the generated dispatch declares.
/// </summary>
/// <remarks>
/// It is the one place a client's JSON becomes a CLR object, so it is also the one place the protocol's
/// <c>-32602</c> is decided. Every read goes through a <see cref="JsonTypeInfo{T}"/> from the
/// source-generated context, so nothing here reflects over a type and the assembly stays AOT-clean.
/// </remarks>
internal static class ProtocolPayload
{
    /// <summary>An absent <c>params</c> member reads as the empty object, so a command with only optional
    /// parameters works without one and a command with required parameters answers <c>-32602</c>.</summary>
    private static ReadOnlySpan<byte> EmptyObject => "{}"u8;

    private static readonly EmptyParameters SharedEmpty = new();

    /// <summary>
    /// Deserializes <paramref name="parameters"/> through <paramref name="typeInfo"/>, turning every failure
    /// into the protocol's invalid-parameters error.
    /// </summary>
    internal static T Read<T>(JsonElement? parameters, JsonTypeInfo<T> typeInfo)
        where T : class
    {
        if (typeof(T) == typeof(EmptyParameters))
        {
            return (T) (object) SharedEmpty;
        }

        if (parameters is { ValueKind: JsonValueKind.Object } obj)
        {
            if (typeof(T) == typeof(EvaluateRequest) && TryReadEvaluate(obj, out var evaluate))
            {
                return (T) (object) evaluate;
            }

            if (typeof(T) == typeof(CallFunctionOnRequest) && TryReadCallFunctionOn(obj, out var call))
            {
                return (T) (object) call;
            }
        }

        try
        {
            var value = parameters is { ValueKind: JsonValueKind.Object } element
                ? element.Deserialize(typeInfo)
                : JsonSerializer.Deserialize(EmptyObject, typeInfo);

            if (value is null)
            {
                Throw.InvalidParams("Invalid parameters", "the params member deserialized to nothing");
            }

            return value;
        }
        catch (JsonException exception)
        {
            // The message names the member and what was wrong with it, which is the half of a -32602 a
            // client author can act on; the code is the half a client library switches on.
            return Throw.InvalidParams<T>("Invalid parameters", exception.Message);
        }
    }

    private static bool TryReadEvaluate(JsonElement obj, out EvaluateRequest request)
    {
        string? expression = null;
        string? objectGroup = null;
        bool? includeCommandLineAPI = null;
        bool? silent = null;
        int? contextId = null;
        bool? returnByValue = null;
        bool? generatePreview = null;
        bool? userGesture = null;
        bool? awaitPromise = null;
        bool? throwOnSideEffect = null;
        double? timeout = null;
        bool? disableBreaks = null;
        bool? replMode = null;
        bool? allowUnsafeEvalBlockedByCSP = null;
        string? uniqueContextId = null;

        foreach (var prop in obj.EnumerateObject())
        {
            var val = prop.Value;
            if (val.ValueKind == JsonValueKind.Null) continue;
            switch (prop.Name)
            {
                case "expression":
                    if (val.ValueKind != JsonValueKind.String) { request = null!; return false; }
                    expression = val.GetString();
                    break;
                case "objectGroup":
                    if (val.ValueKind != JsonValueKind.String) { request = null!; return false; }
                    objectGroup = val.GetString();
                    break;
                case "includeCommandLineAPI":
                    if (!TryReadBool(val, out var b1)) { request = null!; return false; }
                    includeCommandLineAPI = b1;
                    break;
                case "silent":
                    if (!TryReadBool(val, out var b2)) { request = null!; return false; }
                    silent = b2;
                    break;
                case "contextId":
                    if (val.ValueKind != JsonValueKind.Number || !val.TryGetInt32(out var cid)) { request = null!; return false; }
                    contextId = cid;
                    break;
                case "returnByValue":
                    if (!TryReadBool(val, out var b3)) { request = null!; return false; }
                    returnByValue = b3;
                    break;
                case "generatePreview":
                    if (!TryReadBool(val, out var b4)) { request = null!; return false; }
                    generatePreview = b4;
                    break;
                case "userGesture":
                    if (!TryReadBool(val, out var b5)) { request = null!; return false; }
                    userGesture = b5;
                    break;
                case "awaitPromise":
                    if (!TryReadBool(val, out var b6)) { request = null!; return false; }
                    awaitPromise = b6;
                    break;
                case "throwOnSideEffect":
                    if (!TryReadBool(val, out var b7)) { request = null!; return false; }
                    throwOnSideEffect = b7;
                    break;
                case "timeout":
                    if (val.ValueKind != JsonValueKind.Number || !val.TryGetDouble(out var to)) { request = null!; return false; }
                    timeout = to;
                    break;
                case "disableBreaks":
                    if (!TryReadBool(val, out var b8)) { request = null!; return false; }
                    disableBreaks = b8;
                    break;
                case "replMode":
                    if (!TryReadBool(val, out var b9)) { request = null!; return false; }
                    replMode = b9;
                    break;
                case "allowUnsafeEvalBlockedByCSP":
                    if (!TryReadBool(val, out var b10)) { request = null!; return false; }
                    allowUnsafeEvalBlockedByCSP = b10;
                    break;
                case "uniqueContextId":
                    if (val.ValueKind != JsonValueKind.String) { request = null!; return false; }
                    uniqueContextId = val.GetString();
                    break;
                case "serializationOptions":
                    request = null!;
                    return false;
            }
        }

        if (expression is null)
        {
            request = null!;
            return false;
        }

        request = new EvaluateRequest
        {
            Expression = expression,
            ObjectGroup = objectGroup,
            IncludeCommandLineAPI = includeCommandLineAPI,
            Silent = silent,
            ContextId = contextId,
            ReturnByValue = returnByValue,
            GeneratePreview = generatePreview,
            UserGesture = userGesture,
            AwaitPromise = awaitPromise,
            ThrowOnSideEffect = throwOnSideEffect,
            Timeout = timeout,
            DisableBreaks = disableBreaks,
            ReplMode = replMode,
            AllowUnsafeEvalBlockedByCSP = allowUnsafeEvalBlockedByCSP,
            UniqueContextId = uniqueContextId,
        };
        return true;
    }

    private static bool TryReadCallFunctionOn(JsonElement obj, out CallFunctionOnRequest request)
    {
        string? functionDeclaration = null;
        string? objectId = null;
        CallArgument[]? arguments = null;
        bool? silent = null;
        bool? returnByValue = null;
        bool? generatePreview = null;
        bool? userGesture = null;
        bool? awaitPromise = null;
        int? executionContextId = null;
        string? objectGroup = null;
        bool? throwOnSideEffect = null;
        string? uniqueContextId = null;

        foreach (var prop in obj.EnumerateObject())
        {
            var val = prop.Value;
            if (val.ValueKind == JsonValueKind.Null) continue;
            switch (prop.Name)
            {
                case "functionDeclaration":
                    if (val.ValueKind != JsonValueKind.String) { request = null!; return false; }
                    functionDeclaration = val.GetString();
                    break;
                case "objectId":
                    if (val.ValueKind != JsonValueKind.String) { request = null!; return false; }
                    objectId = val.GetString();
                    break;
                case "arguments":
                    if (val.ValueKind != JsonValueKind.Array || !TryReadCallArguments(val, out arguments)) { request = null!; return false; }
                    break;
                case "silent":
                    if (!TryReadBool(val, out var b1)) { request = null!; return false; }
                    silent = b1;
                    break;
                case "returnByValue":
                    if (!TryReadBool(val, out var b2)) { request = null!; return false; }
                    returnByValue = b2;
                    break;
                case "generatePreview":
                    if (!TryReadBool(val, out var b3)) { request = null!; return false; }
                    generatePreview = b3;
                    break;
                case "userGesture":
                    if (!TryReadBool(val, out var b4)) { request = null!; return false; }
                    userGesture = b4;
                    break;
                case "awaitPromise":
                    if (!TryReadBool(val, out var b5)) { request = null!; return false; }
                    awaitPromise = b5;
                    break;
                case "executionContextId":
                    if (val.ValueKind != JsonValueKind.Number || !val.TryGetInt32(out var ecid)) { request = null!; return false; }
                    executionContextId = ecid;
                    break;
                case "objectGroup":
                    if (val.ValueKind != JsonValueKind.String) { request = null!; return false; }
                    objectGroup = val.GetString();
                    break;
                case "throwOnSideEffect":
                    if (!TryReadBool(val, out var b6)) { request = null!; return false; }
                    throwOnSideEffect = b6;
                    break;
                case "uniqueContextId":
                    if (val.ValueKind != JsonValueKind.String) { request = null!; return false; }
                    uniqueContextId = val.GetString();
                    break;
                case "serializationOptions":
                    request = null!;
                    return false;
            }
        }

        if (functionDeclaration is null)
        {
            request = null!;
            return false;
        }

        request = new CallFunctionOnRequest
        {
            FunctionDeclaration = functionDeclaration,
            ObjectId = objectId,
            Arguments = arguments,
            Silent = silent,
            ReturnByValue = returnByValue,
            GeneratePreview = generatePreview,
            UserGesture = userGesture,
            AwaitPromise = awaitPromise,
            ExecutionContextId = executionContextId,
            ObjectGroup = objectGroup,
            ThrowOnSideEffect = throwOnSideEffect,
            UniqueContextId = uniqueContextId,
        };
        return true;
    }

    private static bool TryReadCallArguments(JsonElement array, out CallArgument[] result)
    {
        var count = array.GetArrayLength();
        if (count == 0)
        {
            result = [];
            return true;
        }

        var args = new CallArgument[count];
        var index = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                result = null!;
                return false;
            }

            JsonElement? value = null;
            string? unserializableValue = null;
            string? objectId = null;

            foreach (var prop in item.EnumerateObject())
            {
                var propVal = prop.Value;
                switch (prop.Name)
                {
                    case "value":
                        value = propVal.Clone();
                        break;
                    case "unserializableValue":
                        if (propVal.ValueKind == JsonValueKind.Null) break;
                        if (propVal.ValueKind != JsonValueKind.String) { result = null!; return false; }
                        unserializableValue = propVal.GetString();
                        break;
                    case "objectId":
                        if (propVal.ValueKind == JsonValueKind.Null) break;
                        if (propVal.ValueKind != JsonValueKind.String) { result = null!; return false; }
                        objectId = propVal.GetString();
                        break;
                }
            }

            args[index++] = new CallArgument
            {
                Value = value,
                UnserializableValue = unserializableValue,
                ObjectId = objectId,
            };
        }

        result = args;
        return true;
    }

    private static bool TryReadBool(JsonElement element, out bool value)
    {
        if (element.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (element.ValueKind == JsonValueKind.False) { value = false; return true; }
        value = false;
        return false;
    }
}
