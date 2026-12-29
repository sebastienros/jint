#if NET8_0_OR_GREATER
using Jint.Native;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.WebApi.Streams;

/// <summary>
/// What <see cref="ReadableStreamTee"/> and <see cref="ReadableByteStreamTee"/> share: the reader over the original, the
/// cancellation of the branches, and the errors that reach them.
/// </summary>
/// <remarks>
/// A tee is not work of the evaluation cycle that made it. Both branches and the original can outlive the cycle, and the tee
/// then goes on for whoever reads the branches. It ends with its original, or when a chunk was on its way to the branches,
/// see <see cref="EndWithCycle"/>.
/// </remarks>
internal abstract class StreamTee : IStreamLockHolder, IPromiseWaiter
{
    private protected readonly Engine _engine;
    private protected readonly Realm _realm;
    private protected readonly JsReadableStream _stream;
    private protected readonly PromiseCapability _cancelCapability;

    private protected JsReadableStreamReader _reader;
    private protected bool _reading;
    private protected bool _canceled1;
    private protected bool _canceled2;
    private protected JsReadableStream _branch1 = null!;
    private protected JsReadableStream _branch2 = null!;

    private JsValue _reason1 = JsValue.Undefined;
    private JsValue _reason2 = JsValue.Undefined;

    private protected StreamTee(JsReadableStream stream)
    {
        _engine = stream.Engine;
        _realm = stream.Realm;
        _stream = stream;
        _reader = ReadableStreamOperations.AcquireDefaultReader(stream, holder: this);
        _cancelCapability = StreamPromises.NewPromise(_engine, _realm);
    }

    private protected void SetBranches(JsReadableStream branch1, JsReadableStream branch2)
    {
        _branch1 = branch1;
        _branch2 = branch2;
        branch1.Tee = this;
        branch2.Tee = this;

        ForwardReaderError(_reader);
    }

    /// <summary>
    /// An error in the original reaches both branches through the reader's closed promise, which is the only
    /// channel that reports an error arriving while no read is outstanding.
    /// </summary>
    private protected void ForwardReaderError(JsReadableStreamReader thisReader)
    {
        StreamPromises.UponRejection(_engine, thisReader.ClosedPromise, error =>
        {
            // A rejection from a reader that has since been swapped out belongs to a lock nobody holds any
            // more, and says nothing about the stream.
            if (ReferenceEquals(thisReader, _reader))
            {
                ErrorBranches(error);
            }
        }, this);
    }

    /// <summary>Adds the promises that script has of the branches, which an error in the original reaches.</summary>
    public void AddWaiting(List<JsPromise> waiting)
    {
        _branch1.AddWaiting(waiting);
        _branch2.AddWaiting(waiting);
        _cancelCapability.AddWaiting(waiting);
    }

    /// <summary>
    /// The cancel algorithm of the first branch. The original is only cancelled once both branches have been.
    /// </summary>
    private protected JsPromise Cancel1Algorithm(JsValue reason)
    {
        _canceled1 = true;
        _reason1 = reason;

        if (_canceled2)
        {
            ResolveCancelPromiseWithComposite();
        }

        return StreamPromises.PromiseOf(_cancelCapability);
    }

    /// <summary>The cancel algorithm of the second branch.</summary>
    private protected JsPromise Cancel2Algorithm(JsValue reason)
    {
        _canceled2 = true;
        _reason2 = reason;

        if (_canceled1)
        {
            ResolveCancelPromiseWithComposite();
        }

        return StreamPromises.PromiseOf(_cancelCapability);
    }

    private void ResolveCancelPromiseWithComposite()
    {
        CancelOriginal(new JsArray(_engine, [_reason1, _reason2]));
    }

    /// <summary>
    /// "Resolve cancelPromise with ! ReadableStreamCancel(stream, <paramref name="reason"/>)". Resolving with a promise makes
    /// both branches' <c>cancel()</c> promises adopt the underlying source's outcome, so a source whose <c>cancel()</c>
    /// rejects reports that to whichever branch was cancelled last.
    /// </summary>
    private protected void CancelOriginal(JsValue reason)
        => StreamPromises.Perform(
            _engine,
            _realm,
            (_stream, _cancelCapability, reason),
            static x => x._cancelCapability.Resolve(ReadableStreamOperations.Cancel(x._stream, x.reason)),
            onInterrupted: null,
            _cancelCapability);

    /// <summary>
    /// Errors the original and both branches when a chunk was read and the job that would pass it on was dropped: nothing
    /// would ever read again, and a chunk would be missing. An original that ends with the cycle, or had failed before it
    /// ended, takes the branches with it. Any other tee goes on, also when its read still waits for a chunk.
    /// </summary>
    public void EndWithCycle(JsValue error)
    {
        var requests = _reader is JsReadableStreamBYOBReader byobReader
            ? byobReader.ReadIntoRequests.Count
            : ((JsReadableStreamDefaultReader) _reader).ReadRequests.Count;

        var lostChunk = _reading && requests == 0;
        if (lostChunk || _stream.EndsWithCycle)
        {
            _stream.Abandon(error);
        }

        if (_stream.State == ReadableStreamState.Errored)
        {
            ErrorBranches(_stream.StoredError);
        }
        else if (lostChunk)
        {
            ErrorBranches(error);
        }
        else if (_stream.State == ReadableStreamState.Readable)
        {
            // The reaction to the closed promise was dropped. On a new promise, or a stream that is kept across many cycles
            // would collect the reactions of all of them. Nobody but the tee has the reader.
            _reader.ClosedCapability = StreamPromises.NewPromise(_engine, _realm);
            ForwardReaderError(_reader);
        }
    }

    /// <summary>
    /// A branch was errored alone, because it or its pipe had work pending when the evaluation cycle ended. It counts as
    /// cancelled, or the cancel of the other branch would wait for it for ever. Without a branch left, nobody can reach the
    /// original any more.
    /// </summary>
    /// <returns>The original, when the caller has to abandon it next.</returns>
    internal JsReadableStream? OnBranchAbandoned(JsReadableStream branch, JsValue error)
    {
        if (ReferenceEquals(branch, _branch1))
        {
            _canceled1 = true;
            _reason1 = error;
        }
        else
        {
            _canceled2 = true;
            _reason2 = error;
        }

        if (!_canceled1 || !_canceled2)
        {
            return null;
        }

        _cancelCapability.Resolve(JsValue.Undefined);
        if (_stream.Transform is null)
        {
            return _stream;
        }

        // Both sides of a transform stream. Its readable one is no branch, so this goes no further.
        _stream.Abandon(error);
        return null;
    }

    private void ErrorBranches(JsValue error)
    {
        _branch1.Controller.Error(error);
        _branch2.Controller.Error(error);

        if (!_canceled1 || !_canceled2)
        {
            _cancelCapability.Resolve(JsValue.Undefined);
        }
    }
}
#endif
