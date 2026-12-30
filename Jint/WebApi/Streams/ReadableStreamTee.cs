#if NET8_0_OR_GREATER
using Jint.Native;
using Jint.Runtime;
using Jint.WebApi.StructuredClone;

namespace Jint.WebApi.Streams;

/// <summary>
/// https://streams.spec.whatwg.org/#readable-stream-default-tee — the algorithm behind
/// <c>ReadableStream.prototype.tee()</c>, and the one <c>clone</c> reaches through
/// https://streams.spec.whatwg.org/#readablestream-tee.
/// </summary>
/// <remarks>
/// <para>
/// The two branches read from one reader over the original stream, which is locked for as long as they
/// exist. Each branch has its own queue and its own consumer, so one may run far ahead of the other.
/// </para>
/// <para>
/// <b>Whether the second branch gets the chunk itself or a structured clone of it is the algorithm's
/// <i>cloneForBranch2</i> parameter, and nothing else.</b> <c>tee()</c> passes <see langword="false"/> — the
/// chunks seen in each branch are then the same object, so two consumers of a mutable chunk can interfere
/// with each other, which is the standard's own caveat rather than an implementation shortcut. Every other
/// specification reaches the tee through the "tee a <c>ReadableStream</c>" wrapper, which passes
/// <see langword="true"/>; https://fetch.spec.whatwg.org/#concept-body-clone is the one that matters here,
/// and it is what stops a <c>Response</c> and its <c>clone()</c> sharing a buffer.
/// </para>
/// <para>
/// Cancelling one branch does not cancel the original: only when <i>both</i> have been cancelled is the
/// original cancelled, with an array of the two reasons as its composite reason.
/// </para>
/// </remarks>
internal sealed class ReadableStreamTee : StreamTee
{
    private readonly bool _cloneForBranch2;

    private bool _readAgain;

    private ReadableStreamTee(JsReadableStream stream, bool cloneForBranch2) : base(stream)
    {
        _cloneForBranch2 = cloneForBranch2;
    }

    /// <summary>
    /// Tees <paramref name="stream"/> and returns its two branches, in order.
    /// </summary>
    /// <param name="stream">The stream to tee, which is locked by the tee's own reader for good.</param>
    /// <param name="cloneForBranch2">
    /// The specification's <i>cloneForBranch2</i>: when set, every chunk the second branch is given is a
    /// StructuredClone of the chunk the first branch is given.
    /// </param>
    internal static (JsReadableStream Branch1, JsReadableStream Branch2) Tee(JsReadableStream stream, bool cloneForBranch2)
    {
        var tee = new ReadableStreamTee(stream, cloneForBranch2);

        tee.SetBranches(
            ReadableStreamOperations.CreateReadableStream(
                tee._engine, tee._realm, static () => JsValue.Undefined, tee.PullAlgorithm, tee.Cancel1Algorithm),
            ReadableStreamOperations.CreateReadableStream(
                tee._engine, tee._realm, static () => JsValue.Undefined, tee.PullAlgorithm, tee.Cancel2Algorithm));

        return (tee._branch1, tee._branch2);
    }

    /// <summary>
    /// The pull algorithm both branches share: one read at a time over the original, with a request that
    /// arrives while a read is outstanding remembered rather than started.
    /// </summary>
    private JsPromise PullAlgorithm()
    {
        if (_reading)
        {
            _readAgain = true;
            return StreamPromises.ResolvedWithUndefined(_engine, _realm);
        }

        _reading = true;
        ReadableStreamOperations.DefaultReaderRead((JsReadableStreamDefaultReader) _reader, new TeeReadRequest(this));
        return StreamPromises.ResolvedWithUndefined(_engine, _realm);
    }

    /// <summary>
    /// Step 3.2: a chunk the serializer refuses — a function, a Symbol, a detached buffer — errors BOTH branches with the
    /// <c>DataCloneError</c> and cancels the original with it. The first branch is errored too even though its own chunk was
    /// fine, and <c>reading</c> is deliberately left set: this read is the tee's last.
    /// </summary>
    private void OnCloneFailed(JsValue error)
    {
        ReadableStreamDefaultControllerOperations.Error(_branch1.DefaultController, error);
        ReadableStreamDefaultControllerOperations.Error(_branch2.DefaultController, error);
        CancelOriginal(error);
    }

    /// <summary>
    /// The read request the shared pull uses. Its chunk steps are deliberately deferred by one microtask:
    /// an error in the original is only observable through the reader's closed promise, which takes a
    /// microtask to react to, and a synchronously available chunk must not overtake it.
    /// </summary>
    private sealed class TeeReadRequest : ReadRequest
    {
        private readonly ReadableStreamTee _tee;

        internal TeeReadRequest(ReadableStreamTee tee)
        {
            _tee = tee;
        }

        internal override void ChunkSteps(JsValue chunk)
        {
            // The current cycle, not the one the tee began in: the chunk goes to the two branches and nowhere else, and
            // dropping it would leave branches that outlived the cycle waiting for it.
            _tee._engine.AddToEventLoop(() =>
            {
                _tee._readAgain = false;

                // Step 3: "let chunk1 and chunk2 be chunk" — the two branches receive the very same object
                // unless cloneForBranch2 asks for the second to get a StructuredClone of it.
                var chunk2 = chunk;

                if (!_tee._canceled2 && _tee._cloneForBranch2)
                {
                    Exception? thrown = null;
                    try
                    {
                        // The clone reads properties, and a getter is script.
                        chunk2 = StreamPromises.Perform(
                            _tee._engine,
                            _tee._realm,
                            (_tee, chunk),
                            static x => StructuredCloner.Clone(x._tee._engine, x._tee._realm, x.chunk, transferList: null),
                            static (x, error) => x._tee.OnCloneFailed(error),
                            _tee);
                    }
                    catch (Exception e) when (ThrowCompletion.Is(e, ref thrown))
                    {
                        _tee.OnCloneFailed(ThrowCompletion.ValueOf(thrown, _tee._realm));
                        return;
                    }
                }

                if (!_tee._canceled1)
                {
                    ReadableStreamDefaultControllerOperations.Enqueue(_tee._branch1.DefaultController, chunk);
                }

                if (!_tee._canceled2)
                {
                    ReadableStreamDefaultControllerOperations.Enqueue(_tee._branch2.DefaultController, chunk2);
                }

                _tee._reading = false;
                if (_tee._readAgain)
                {
                    _tee.PullAlgorithm();
                }
            }, EventLoopJobKind.Task);
        }

        /// <remarks>
        /// A branch can be the original of another tee, so this goes on through all tees at once, as the standard has it.
        /// Script can tell the difference only so deep that the stack runs low: from there on, the branches close one job
        /// later than their original. Until then the read counts as running, for <see cref="StreamTee.EndWithCycle"/>.
        /// </remarks>
        internal override void CloseSteps()
            => StreamPromises.PerformOrQueue(_tee._engine, this, static x => x.CloseBranches());

        private void CloseBranches()
        {
            _tee._reading = false;

            if (!_tee._canceled1)
            {
                ReadableStreamDefaultControllerOperations.Close(_tee._branch1.DefaultController);
            }

            if (!_tee._canceled2)
            {
                ReadableStreamDefaultControllerOperations.Close(_tee._branch2.DefaultController);
            }

            if (!_tee._canceled1 || !_tee._canceled2)
            {
                _tee._cancelCapability.Resolve(JsValue.Undefined);
            }
        }

        /// <remarks>The branches learn the error from the reader's closed promise.</remarks>
        internal override void ErrorSteps(JsValue error) => _tee._reading = false;
    }
}
#endif
