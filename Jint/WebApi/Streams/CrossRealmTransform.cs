#if NET8_0_OR_GREATER
using System.Diagnostics.CodeAnalysis;
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;
using Jint.WebApi.Messaging;

namespace Jint.WebApi.Streams;

/// <summary>
/// The "cross-realm transform" abstract operations — the identity transform whose writable side is in one
/// realm and whose readable side is in another, which is the whole mechanism behind a transferred stream.
/// <para>
/// https://streams.spec.whatwg.org/#transferrable-streams
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// <b>Everything crosses as a <c>MessagePort</c> message, and deliberately so.</b> The standard's
/// <c>PackAndPostMessage</c> builds an ordinary object <c>{ type, value }</c> and runs the <i>message port
/// post message steps</i> on it, "to avoid having to duplicate" them — so a chunk is structured-serialized on
/// the sending engine, travels as an engine-neutral
/// <see cref="StructuredClone.SerializationRecord"/>, and is deserialized into the receiving realm, exactly as
/// any other message. A chunk that cannot be cloned therefore fails the way the standard says it does, at the
/// write, with the <c>DataCloneError</c> reported to the other side as well.
/// </para>
/// <para>
/// The protocol is four message types on one channel. Sender to receiver: <c>chunk</c> carrying the value,
/// <c>close</c>, and <c>error</c> carrying the reason. Receiver to sender: <c>pull</c>, which is the only
/// backpressure signal there is — the writable side starts with an unresolved backpressure promise and the
/// readable side's high water mark is 0, so the first chunk is not posted until the receiving script actually
/// reads, and one <c>pull</c> releases exactly one chunk.
/// </para>
/// <para>
/// <b>Both ends run on their own engine's own pump, and neither runs on the other's.</b> A cross-engine
/// transferred stream is two engines that have to be pumped: a chunk written on the sender is a task on the
/// receiver, so an engine nobody pumps receives nothing — the same contract a <c>MessagePort</c> carries, and
/// for the same reason, since a port is exactly what this is.
/// </para>
/// <para>
/// <b>One thing here is Jint's and not the standard's</b>, and it is the reason a transferred stream cannot
/// leave a pipe running against nothing. HTML's post message steps drop a message posted into a disentangled
/// channel without telling anybody, so <c>PackAndPostMessage</c> cannot fail that way and the standard's
/// writable side would go on draining its source into a channel whose far end has been ended — by a message
/// that was serialized and never delivered, by a <c>close()</c>, or by a <c>RestoreGlobalSnapshot</c> on the
/// receiving engine — and then report that it closed. The port therefore tells the stream when the other end is gone
/// (<see cref="JsMessagePort.ChannelLostHandler"/>), and the write, close and pull algorithms ask
/// <see cref="TryEndLostChannel"/> first, because that notice is a task and they can run before it. Chunks that have arrived
/// stay readable, as after a close, and the stream is errored when the last one is taken.
/// </para>
/// <para>
/// The notice also reaches a readable side whose other end failed with an error that could not be sent
/// (<see cref="CrossRealmTransformSendError"/>). The standard has no step for that end, so a read there would wait for ever.
/// </para>
/// <para>
/// A stream that a read or a write waits for is kept by its engine until that is settled, and its port keeps the one at the
/// other end (<see cref="JsStream"/>). Any other stream can be collected, with both ports, once nothing in either engine refers
/// to it. Nobody is told then, not even somebody who waits for <c>closed</c>.
/// </para>
/// <para>
/// The notice carries nothing: closing a side only queues a job on the engine of the other end, as a message does, and
/// that job finds the side closed and creates the error in its own realm. So the two engines may be on two threads.
/// </para>
/// <para>
/// When the engine of the stream itself ends its evaluation cycle, its port is closed and the stream is errored
/// with it, whether or not anybody uses it: see <see cref="JsStream.HasOpenChannel"/>.
/// </para>
/// </remarks>
internal static class CrossRealmTransform
{
    /// <summary>The message's <c>type</c> key, https://streams.spec.whatwg.org/#abstract-opdef-packandpostmessage.</summary>
    private static readonly JsString _typeKey = new("type");

    /// <summary>The message's <c>value</c> key.</summary>
    private static readonly JsString _valueKey = new("value");

    private static readonly JsString _chunkType = new("chunk");

    private static readonly JsString _closeType = new("close");

    private static readonly JsString _errorType = new("error");

    private static readonly JsString _pullType = new("pull");

    /// <summary>The size algorithm both sides get: "an algorithm that returns 1".</summary>
    private static readonly Func<JsValue, double> _sizeOfOne = static _ => 1;

    /// <summary>
    /// https://streams.spec.whatwg.org/#abstract-opdef-setupcrossrealmtransformreadable — the receiving half:
    /// a readable stream whose chunks arrive over <paramref name="port"/>.
    /// </summary>
    internal static void SetUpReadable(JsReadableStream stream, JsMessagePort port)
    {
        var engine = stream.Engine;
        var realm = stream.Realm;

        var controller = new JsReadableStreamDefaultController(engine, realm)
        {
            _prototype = realm.Intrinsics.ReadableStreamDefaultController.PrototypeObject,
        };

        stream.HasOpenChannel = true;

        // "Add a handler for port's message event." See JsMessagePort.InternalMessageHandler for why this is a
        // delegate rather than a listener; there is no messageerror handler because Jint never fires one — a
        // record built by this engine's own serializer always deserializes, which JsMessagePort documents.
        port.InternalMessageHandler = data =>
        {
            if (!TryReadMessage(data, out var type, out var value))
            {
                // The standard asserts here and notes that "the input might come from an untrusted context".
                // In Jint it cannot: neither port of the pair a transfer creates is ever handed to script, so
                // the only writer of these messages is the sending half below. Refusing the message rather
                // than trusting it costs one test and keeps that reasoning from having to hold forever.
                return;
            }

            if (type.Equals(_chunkType))
            {
                ReadableStreamDefaultControllerOperations.Enqueue(controller, value);

                // Nobody waits any more when that was the chunk for the last read.
                stream.UpdateEntry();
                return;
            }

            if (type.Equals(_closeType))
            {
                ReadableStreamDefaultControllerOperations.Close(controller);
                Disentangle(stream, port);
                return;
            }

            if (type.Equals(_errorType))
            {
                ReadableStreamDefaultControllerOperations.Error(controller, value);
                Disentangle(stream, port);
            }
        };

        port.ChannelLostHandler = () =>
        {
            if (!controller.Queue.IsEmpty)
            {
                // Erroring would throw away what has arrived. With a high water mark of 0 nothing would pull once the last
                // chunk is taken, so the mark is raised: that pull finds the channel lost.
                controller.StrategyHighWaterMark = 1;
                return;
            }

            if (TryEndLostChannel(stream, port, out var lost))
            {
                ReadableStreamDefaultControllerOperations.Error(controller, lost);
            }
        };

        // "Enable port's port message queue" — which is what makes whatever the transfer brought with it, and
        // whatever the sender has posted since, reach the handler above.
        port.Start();

        ReadableStreamOperations.SetUpDefaultController(
            stream,
            controller,
            startAlgorithm: static () => JsValue.Undefined,
            pullAlgorithm: () =>
            {
                // Jint's addition; see the class remarks. A source that can never send again is a stream that
                // will never produce another chunk, so it is errored rather than left readable forever. A failed pull
                // does that one step later, when whoever has just taken the last chunk, such as a tee, has passed it on.
                if (TryEndLostChannel(stream, port, out var lost))
                {
                    return StreamPromises.RejectedWith(engine, realm, lost, handled: true);
                }

                // "Perform ! PackAndPostMessage(port, "pull", undefined)": undefined always serializes, so the
                // standard's `!` holds and there is nothing to handle.
                PackAndPostMessage(port, _pullType, JsValue.Undefined);
                return StreamPromises.ResolvedWithUndefined(engine, realm);
            },
            cancelAlgorithm: reason =>
            {
                var failure = PackAndPostMessageHandlingError(stream, port, _errorType, reason);
                Disentangle(stream, port);

                return failure is null
                    ? StreamPromises.ResolvedWithUndefined(engine, realm)
                    : StreamPromises.RejectedWith(engine, realm, failure);
            },
            highWaterMark: 0,
            sizeAlgorithm: _sizeOfOne);
    }

    /// <summary>
    /// https://streams.spec.whatwg.org/#abstract-opdef-setupcrossrealmtransformwritable — the sending half: a
    /// writable stream that posts everything written to it over <paramref name="port"/>.
    /// </summary>
    internal static void SetUpWritable(JsWritableStream stream, JsMessagePort port)
    {
        var engine = stream.Engine;
        var realm = stream.Realm;

        var controller = new JsWritableStreamDefaultController(engine, realm)
        {
            _prototype = realm.Intrinsics.WritableStreamDefaultController.PrototypeObject,
        };

        stream.HasOpenChannel = true;

        // "Let backpressurePromise be a new promise" — pending, so the very first chunk waits for the
        // receiver's first read. Null stands for the standard's "undefined", i.e. nothing to wait on.
        PromiseCapability? backpressure = StreamPromises.NewPromise(engine, realm);

        void ReleaseBackpressure()
        {
            if (backpressure is not { } pending)
            {
                return;
            }

            backpressure = null;
            pending.Resolve(JsValue.Undefined);
        }

        port.InternalMessageHandler = data =>
        {
            if (!TryReadMessage(data, out var type, out var value))
            {
                return;
            }

            if (type.Equals(_pullType))
            {
                ReleaseBackpressure();
                return;
            }

            if (type.Equals(_errorType))
            {
                WritableStreamDefaultControllerOperations.ErrorIfNeeded(controller, value);

                // Released after the error too: a write already waiting must not stay parked on a channel
                // that has just reported failure.
                ReleaseBackpressure();
            }
        };

        port.ChannelLostHandler = () =>
        {
            if (!TryEndLostChannel(stream, port, out var lost))
            {
                return;
            }

            WritableStreamDefaultControllerOperations.ErrorIfNeeded(controller, lost);

            // A write that waits for the next pull fails: its chunk goes nowhere.
            if (backpressure is { } pending)
            {
                backpressure = null;
                StreamPromises.RejectHandled(pending, lost);
            }
        };

        port.Start();

        WritableStreamDefaultControllerOperations.SetUp(
            stream,
            controller,
            startAlgorithm: static () => JsValue.Undefined,
            writeAlgorithm: chunk =>
            {
                // Jint's addition; see the class remarks. Checked before the backpressure wait rather than
                // after it, because the pull that would end that wait is exactly what a channel with no far
                // end can no longer send.
                if (TryEndLostChannel(stream, port, out var lost))
                {
                    return StreamPromises.RejectedWith(engine, realm, lost);
                }

                // Step 1, "if backpressurePromise is undefined, set it to a promise resolved with undefined",
                // as a local rather than as an assignment: the reaction below replaces it unconditionally, and
                // the only reader in between — ReleaseBackpressure — treats null and an already-resolved
                // promise identically.
                var waitOn = backpressure is { } pending
                    ? StreamPromises.PromiseOf(pending)
                    : StreamPromises.ResolvedWithUndefined(engine, realm);

                return StreamPromises.TransformPromiseWith(
                    engine,
                    realm,
                    waitOn,
                    _ =>
                    {
                        // A fresh one before the post, so the next chunk waits for the next pull.
                        backpressure = StreamPromises.NewPromise(engine, realm);

                        var failure = PackAndPostMessageHandlingError(stream, port, _chunkType, chunk);
                        if (failure is null)
                        {
                            return JsValue.Undefined;
                        }

                        Disentangle(stream, port);

                        // The reaction's abrupt completion is what rejects the derived promise, which is the
                        // write's own promise: an uncloneable chunk fails that write and errors the stream.
                        throw new JavaScriptException(failure);
                    },
                    onRejected: null);
            },
            closeAlgorithm: () =>
            {
                // Jint's addition too: the close would be reported as done, and nobody would have been told of it.
                if (TryEndLostChannel(stream, port, out var lost))
                {
                    return StreamPromises.RejectedWith(engine, realm, lost);
                }

                PackAndPostMessage(port, _closeType, JsValue.Undefined);
                Disentangle(stream, port);
                return StreamPromises.ResolvedWithUndefined(engine, realm);
            },
            abortAlgorithm: reason =>
            {
                var failure = PackAndPostMessageHandlingError(stream, port, _errorType, reason);
                Disentangle(stream, port);

                return failure is null
                    ? StreamPromises.ResolvedWithUndefined(engine, realm)
                    : StreamPromises.RejectedWith(engine, realm, failure);
            },
            highWaterMark: 1,
            sizeAlgorithm: _sizeOfOne);
    }

    /// <summary>
    /// https://streams.spec.whatwg.org/#abstract-opdef-packandpostmessage — build <c>{ type, value }</c> and
    /// run the message port post message steps on it.
    /// </summary>
    /// <remarks>
    /// The object's prototype is null, which the standard asks for so that <c>%Object.prototype%</c> cannot
    /// interfere. It survives only as far as the serializer: structured cloning never carries a prototype, so
    /// what the far side reads is an ordinary object of its own realm — whose own <c>type</c> and
    /// <c>value</c> properties still outrank anything a script put on <c>Object.prototype</c> there.
    /// </remarks>
    private static void PackAndPostMessage(JsMessagePort port, JsString type, JsValue value)
    {
        var message = ObjectInstance.OrdinaryObjectCreate(port.Engine, proto: null);
        message.CreateDataProperty(_typeKey, type);
        message.CreateDataProperty(_valueKey, value);

        port.PostMessage(message, transferList: null);
    }

    /// <summary>
    /// https://streams.spec.whatwg.org/#abstract-opdef-packandpostmessagehandlingerror — the same, reporting a
    /// failure to the other side before handing it back.
    /// </summary>
    /// <returns>
    /// The value the post threw, or <see langword="null"/> when it did not — the completion record the
    /// standard returns, in the one shape a caller here ever inspects.
    /// </returns>
    private static JsValue? PackAndPostMessageHandlingError(JsStream stream, JsMessagePort port, JsString type, JsValue value)
    {
        Exception? thrown = null;
        try
        {
            // The clone reads properties, and a getter is script. When that is interrupted, nobody disentangles the port.
            StreamPromises.Perform(
                stream.Engine,
                stream.Realm,
                (stream, port, type, value),
                static x => PackAndPostMessage(x.port, x.type, x.value),
                static (x, error) =>
                {
                    CrossRealmTransformSendError(x.port, error);
                    Disentangle(x.stream, x.port);
                },
                stream);
            return null;
        }
        catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
        {
            var error = ThrowCompletion.ValueOf(thrown, port._realm);
            CrossRealmTransformSendError(port, error);
            return error;
        }
    }

    /// <summary>
    /// https://streams.spec.whatwg.org/#abstract-opdef-crossrealmtransformsenderror — "As we are already in an
    /// errored state when this abstract operation is performed, we cannot handle further errors, so we just
    /// discard them."
    /// </summary>
    private static void CrossRealmTransformSendError(JsMessagePort port, JsValue error)
    {
        try
        {
            PackAndPostMessage(port, _errorType, error);
        }
        catch (Exception e) when (ThrowCompletion.Is(e))
        {
            // Discarded, as the note says. An error value that cannot itself be cloned — a DOMException can
            // always be — leaves the far side to learn only that the channel is lost.
        }
    }

    /// <summary>
    /// "Disentangle port". HTML's disentangle is two-sided, and so is closing a side here: the peer's
    /// <c>postMessage</c> consults it and finds it has no target — see <c>MessagePortEndpoint</c>.
    /// </summary>
    private static void Disentangle(JsStream stream, JsMessagePort port)
    {
        port.Close();
        stream.HasOpenChannel = false;
    }

    /// <summary>
    /// Whether nothing can cross the channel any more although the stream has not ended, and what to error the stream with
    /// for that. Jint's, not the standard's; see the class remarks.
    /// </summary>
    /// <remarks>
    /// It can only answer yes where the standard leaves a stream that never ends: every orderly shutdown sends <c>close</c>
    /// or <c>error</c> <i>before</i> disentangling, and that message is still on the queue that
    /// <see cref="JsMessagePort.IsChannelExhausted"/> consults. The exception is an <c>error</c> that could not be cloned,
    /// see <see cref="CrossRealmTransformSendError"/>.
    /// </remarks>
    private static bool TryEndLostChannel(JsStream stream, JsMessagePort port, [NotNullWhen(true)] out JsValue? error)
    {
        if (!port.IsChannelExhausted)
        {
            error = null;
            return false;
        }

        Disentangle(stream, port);
        error = stream.Realm.Intrinsics.TypeError.Construct(
            "The transferred stream's channel was closed before the stream finished");
        return true;
    }

    /// <summary>
    /// Reads the two properties the message carries. The standard asserts their shape; this returns
    /// <see langword="false"/> instead, for the reason the readable side's handler gives.
    /// </summary>
    private static bool TryReadMessage(JsValue data, out JsString type, out JsValue value)
    {
        if (data is ObjectInstance envelope && envelope.Get(_typeKey) is JsString messageType)
        {
            type = messageType;
            value = envelope.Get(_valueKey);
            return true;
        }

        type = JsString.Empty;
        value = JsValue.Undefined;
        return false;
    }
}
#endif
