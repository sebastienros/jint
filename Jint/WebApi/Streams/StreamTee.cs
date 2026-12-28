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
/// then goes on for whoever reads the branches. Only a chunk that was on its way to them ends it, see
/// <see cref="EndWithCycle"/>.
/// </remarks>
internal abstract class StreamTee : IStreamLockHolder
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
    private int _generation;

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
        _generation = _engine.EventLoopGeneration;
        StreamPromises.UponRejection(_engine, thisReader.ClosedPromise, error =>
        {
            // A rejection from a reader that has since been swapped out belongs to a lock nobody holds any
            // more, and says nothing about the stream.
            if (ReferenceEquals(thisReader, _reader))
            {
                ErrorBranches(error);
            }
        });
    }

    /// <summary>A read of the original has failed. The branches learn it from the reader's closed promise.</summary>
    private protected void OnReadFailed(JsValue error)
    {
        _reading = false;

        // Unless that reaction was dropped with its cycle. A branch that has no read outstanding comes here with its next
        // pull.
        if (_engine.HasCycleEnded(_generation))
        {
            ErrorBranches(error);
        }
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
        var compositeReason = new JsArray(_engine, [_reason1, _reason2]);
        var cancelResult = ReadableStreamOperations.Cancel(_stream, compositeReason);

        // Resolving with a promise makes both branches' cancel() promises adopt the underlying source's
        // outcome, so a source whose cancel() rejects reports that to whichever branch was cancelled last.
        _cancelCapability.Resolve(cancelResult);
    }

    /// <summary>
    /// Errors the original and both branches when a chunk was read and the job that would pass it on was dropped: nothing
    /// would ever read again, and a chunk would be missing. A tee whose read still waits for a chunk goes on.
    /// </summary>
    public void EndWithCycle(JsValue error)
    {
        var requests = _reader is JsReadableStreamBYOBReader byobReader
            ? byobReader.ReadIntoRequests.Count
            : ((JsReadableStreamDefaultReader) _reader).ReadRequests.Count;

        if (_reading && requests == 0)
        {
            _stream.Abandon(error);
            ErrorBranches(error);
        }
    }

    /// <summary>
    /// A branch was errored alone, because it or its pipe had work pending when the evaluation cycle ended. It counts as
    /// cancelled, or the cancel of the other branch would wait for it for ever. Without a branch left, nobody can reach the
    /// original any more.
    /// </summary>
    internal void OnBranchAbandoned(JsReadableStream branch, JsValue error)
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

        if (_canceled1 && _canceled2)
        {
            _stream.Abandon(error);
            _cancelCapability.Resolve(JsValue.Undefined);
        }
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
