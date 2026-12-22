using System.Numerics;
using System.Text.Json;
using Jint.DevTools.Domains;
using Jint.DevTools.Protocol;
using Jint.DevTools.Protocol.Runtime;
using Jint.Native;
using Jint.Tests.DevTools.Session;

namespace Jint.Tests.DevTools.Protocol;

public sealed class ProtocolPayloadAndCallArgumentsTests
{
    [Test]
    public void EmptyParametersReturnsSharedInstanceForNullOrEmptyObject()
    {
        var fromNull = ProtocolPayload.Read(null, ProtocolJsonContext.Default.EmptyParameters);
        using var doc = JsonDocument.Parse("{}");
        var fromEmpty = ProtocolPayload.Read(doc.RootElement, ProtocolJsonContext.Default.EmptyParameters);

        fromNull.Should().BeSameAs(fromEmpty);
    }

    [Test]
    public void EvaluateRequestFastPathReadsAllFieldsAndIgnoresNullAndUnknownFields()
    {
        using var doc = JsonDocument.Parse(
            """
            {
              "expression": "1 + 2",
              "objectGroup": "console",
              "includeCommandLineAPI": true,
              "silent": false,
              "contextId": 7,
              "returnByValue": true,
              "generatePreview": false,
              "userGesture": true,
              "awaitPromise": true,
              "throwOnSideEffect": false,
              "timeout": 125.5,
              "disableBreaks": true,
              "replMode": true,
              "allowUnsafeEvalBlockedByCSP": false,
              "uniqueContextId": "ctx-7",
              "ignoredNull": null,
              "unknownExtra": 999
            }
            """);

        var request = ProtocolPayload.Read(doc.RootElement, ProtocolJsonContext.Default.RuntimeEvaluateRequest);

        request.Expression.Should().Be("1 + 2");
        request.ObjectGroup.Should().Be("console");
        request.IncludeCommandLineAPI.Should().BeTrue();
        request.Silent.Should().BeFalse();
        request.ContextId.Should().Be(7);
        request.ReturnByValue.Should().BeTrue();
        request.GeneratePreview.Should().BeFalse();
        request.UserGesture.Should().BeTrue();
        request.AwaitPromise.Should().BeTrue();
        request.ThrowOnSideEffect.Should().BeFalse();
        request.Timeout.Should().Be(125.5);
        request.DisableBreaks.Should().BeTrue();
        request.ReplMode.Should().BeTrue();
        request.AllowUnsafeEvalBlockedByCSP.Should().BeFalse();
        request.UniqueContextId.Should().Be("ctx-7");
    }

    [Test]
    public void EvaluateRequestFallsBackCleanlyForSerializationOptions()
    {
        using var doc = JsonDocument.Parse(
            """
            {
              "expression": "({ a: 1 })",
              "serializationOptions": { "serialization": "deep", "maxDepth": 2 }
            }
            """);

        var request = ProtocolPayload.Read(doc.RootElement, ProtocolJsonContext.Default.RuntimeEvaluateRequest);

        request.Expression.Should().Be("({ a: 1 })");
        request.SerializationOptions.Should().NotBeNull();
        request.SerializationOptions!.Serialization.Should().Be(SerializationOptionsSerializationValues.Deep);
        request.SerializationOptions.MaxDepth.Should().Be(2);
    }

    [TestCase("{}")]
    [TestCase("""{"expression": 123}""")]
    [TestCase("""{"expression": "1", "returnByValue": "yes"}""")]
    [TestCase("""{"expression": "1", "contextId": "seven"}""")]
    [TestCase("""{"expression": "1", "contextId": 1.5}""")]
    [TestCase("""{"expression": "1", "timeout": "fast"}""")]
    public void EvaluateRequestInvalidPayloadsThrowInvalidParams(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Action act = () => ProtocolPayload.Read(doc.RootElement, ProtocolJsonContext.Default.RuntimeEvaluateRequest);

        act.Should().Throw<ProtocolException>()
            .Which.Code.Should().Be(ProtocolErrorCodes.InvalidParams);
    }

    [Test]
    public void CallFunctionOnRequestFastPathReadsAllFieldsAndClonesCallArgumentValues()
    {
        CallFunctionOnRequest request;
        using (var doc = JsonDocument.Parse(
            """
            {
              "functionDeclaration": "function(a, b, c, d, e) { return [a, b, c, d, e]; }",
              "objectId": "obj-1",
              "arguments": [
                { "value": "hello" },
                { "value": null },
                { "unserializableValue": "NaN" },
                { "objectId": "handle-2" },
                {}
              ],
              "silent": true,
              "returnByValue": true,
              "generatePreview": false,
              "userGesture": true,
              "awaitPromise": false,
              "executionContextId": 3,
              "objectGroup": "grp",
              "throwOnSideEffect": true,
              "uniqueContextId": "u-3"
            }
            """))
        {
            request = ProtocolPayload.Read(doc.RootElement, ProtocolJsonContext.Default.RuntimeCallFunctionOnRequest);
        }

        // Source JsonDocument is now disposed; cloned CallArgument values must remain readable.
        request.FunctionDeclaration.Should().StartWith("function(a, b, c, d, e)");
        request.ObjectId.Should().Be("obj-1");
        request.Silent.Should().BeTrue();
        request.ReturnByValue.Should().BeTrue();
        request.GeneratePreview.Should().BeFalse();
        request.UserGesture.Should().BeTrue();
        request.AwaitPromise.Should().BeFalse();
        request.ExecutionContextId.Should().Be(3);
        request.ObjectGroup.Should().Be("grp");
        request.ThrowOnSideEffect.Should().BeTrue();
        request.UniqueContextId.Should().Be("u-3");
        request.Arguments.Should().HaveCount(5);
        request.Arguments![0].Value!.Value.GetString().Should().Be("hello");
        request.Arguments[1].Value!.Value.ValueKind.Should().Be(JsonValueKind.Null);
        request.Arguments[2].UnserializableValue.Should().Be("NaN");
        request.Arguments[3].ObjectId.Should().Be("handle-2");
        request.Arguments[4].Value.Should().BeNull();
    }

    [TestCase("{}")]
    [TestCase("""{"functionDeclaration": 42}""")]
    [TestCase("""{"functionDeclaration": "f", "arguments": "not-an-array"}""")]
    [TestCase("""{"functionDeclaration": "f", "arguments": [123]}""")]
    [TestCase("""{"functionDeclaration": "f", "arguments": [{"unserializableValue": 1}]}""")]
    [TestCase("""{"functionDeclaration": "f", "arguments": [{"objectId": true}]}""")]
    public void CallFunctionOnRequestInvalidPayloadsThrowInvalidParams(string json)
    {
        using var doc = JsonDocument.Parse(json);
        Action act = () => ProtocolPayload.Read(doc.RootElement, ProtocolJsonContext.Default.RuntimeCallFunctionOnRequest);

        act.Should().Throw<ProtocolException>()
            .Which.Code.Should().Be(ProtocolErrorCodes.InvalidParams);
    }

    [Test]
    public void CallArgumentsDirectMaterializationHandlesAllJsonTypesProtoAndUnserializables()
    {
        using var engine = new Engine();
        var target = new UnpumpedTarget(engine);
        var owner = new object();

        var held = engine.Evaluate("({ marker: 77 })").AsObject();
        var handle = target.Runtime.RemoteObjects.Register(owner, held, objectGroup: null);

        using var doc = JsonDocument.Parse(
            $$"""
            {
              "functionDeclaration": "function() {}",
              "arguments": [
                { "value": "text" },
                { "value": 42.5 },
                { "value": true },
                { "value": false },
                { "value": null },
                {},
                { "value": [] },
                { "value": [1, ["nested", true, null]] },
                { "value": { "a": 1, "__proto__": { "polluted": true } } },
                { "unserializableValue": "NaN" },
                { "unserializableValue": "Infinity" },
                { "unserializableValue": "-Infinity" },
                { "unserializableValue": "-0" },
                { "unserializableValue": "123456789012345678901234567890n" },
                { "objectId": "{{handle}}" }
              ]
            }
            """);

        var request = ProtocolPayload.Read(doc.RootElement, ProtocolJsonContext.Default.RuntimeCallFunctionOnRequest);
        var resolved = CallArguments.Resolve(target, request.Arguments);

        resolved.Should().HaveCount(15);
        resolved[0].AsString().Should().Be("text");
        resolved[1].AsNumber().Should().Be(42.5);
        resolved[2].Should().Be(JsBoolean.True);
        resolved[3].Should().Be(JsBoolean.False);
        resolved[4].Should().Be(JsValue.Null);
        resolved[5].Should().Be(JsValue.Undefined);
        resolved[6].AsArray().Length.Should().Be(0);

        var nested = resolved[7].AsArray();
        nested.Length.Should().Be(2);
        nested.Get(0).AsNumber().Should().Be(1);
        nested.Get(1).AsArray().Get(0).AsString().Should().Be("nested");

        var obj = resolved[8].AsObject();
        obj.Get("a").AsNumber().Should().Be(1);
        obj.HasOwnProperty("__proto__").Should().BeTrue("__proto__ must be materialized as an own data property like JSON.parse");
        obj.GetOwnProperty("__proto__").Value.AsObject().Get("polluted").AsBoolean().Should().BeTrue();
        engine.Evaluate("({}).polluted").Should().Be(JsValue.Undefined);

        double.IsNaN(resolved[9].AsNumber()).Should().BeTrue();
        double.IsPositiveInfinity(resolved[10].AsNumber()).Should().BeTrue();
        double.IsNegativeInfinity(resolved[11].AsNumber()).Should().BeTrue();
        double.IsNegative(resolved[12].AsNumber()).Should().BeTrue();
        resolved[12].AsNumber().Should().Be(0d);
        resolved[13].ToObject().Should().Be(BigInteger.Parse("123456789012345678901234567890"));
        resolved[14].AsObject().Get("marker").AsNumber().Should().Be(77);

        Action bad = () => CallArguments.Resolve(target, new CallArgument { UnserializableValue = "bogus" });
        bad.Should().Throw<ProtocolException>();
    }

    [Test]
    public void RemoteObjectMapperBooleanValuesAreConsistentAcrossRepeatedMappings()
    {
        using var engine = new Engine();
        var target = new UnpumpedTarget(engine);
        var mapper = new RemoteObjectMapper(target, new object());

        var t1 = mapper.Describe(JsBoolean.True, RemoteObjectRequest.From(byValue: false, generatePreview: false, objectGroup: null));
        var t2 = mapper.Describe(JsBoolean.True, RemoteObjectRequest.From(byValue: true, generatePreview: true, objectGroup: "g"));
        var f1 = mapper.Describe(JsBoolean.False, RemoteObjectRequest.From(byValue: false, generatePreview: false, objectGroup: null));
        var f2 = mapper.Describe(JsBoolean.False, RemoteObjectRequest.From(byValue: true, generatePreview: true, objectGroup: "g"));

        t1.Type.Should().Be(RemoteObjectTypeValues.Boolean);
        t1.Value!.Value.GetBoolean().Should().BeTrue();
        t2.Should().BeSameAs(t1);

        f1.Type.Should().Be(RemoteObjectTypeValues.Boolean);
        f1.Value!.Value.GetBoolean().Should().BeFalse();
        f2.Should().BeSameAs(f1);
    }
}
