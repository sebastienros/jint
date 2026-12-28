using Jint.Browser.Dom;
using Jint.HtmlParser;
using Jint.Native;
using Jint.Runtime;
using Jint.WebApi.Timers;

namespace Jint.Browser.Runtime;

/// <summary>
/// <c>requestAnimationFrame</c>: callbacks collected into a batch that the engine's timer queue fires
/// <see cref="BrowserOptions.AnimationFrameInterval"/> after the batch was requested.
/// </summary>
/// <remarks>
/// <para>
/// There is nothing to paint, so a frame is a scheduling concept only — but it is the scheduling concept a
/// page's animation, layout-measurement and "wait for the next tick" code is written against, and a page
/// whose <c>requestAnimationFrame</c> never fires simply stops. One timer entry per batch rather than one per
/// callback, so a page that requests a frame from inside a frame costs one timer, not one per callback.
/// </para>
/// <para>
/// The windows of the page's frames share the lane, as documents of one event loop share one
/// <a href="https://html.spec.whatwg.org/multipage/webappapis.html#update-the-rendering">update of the rendering</a>. It
/// runs their callbacks document by document, and those of a document that is not fully active any more never run.
/// </para>
/// <para>
/// A callback that throws is recorded and the rest of the batch still runs, which is what a browser does: the
/// callbacks of one frame are independent of each other — and each of them returns to a microtask checkpoint,
/// for the reason <see cref="Engine.CleanUpAfterRunningScript"/> gives.
/// </para>
/// <para>
/// The interval is the page's <see cref="BrowserOptions.AnimationFrameInterval"/>, 16 ms by default, and is
/// not adjusted for how long the callbacks took: that would be a rendering decision, and there is no
/// rendering to make it from. Automation clients wait for frames, which is why the interval is the host's.
/// </para>
/// </remarks>
internal sealed class AnimationFrameLane
{
    private readonly PageRuntime _runtime;
    private readonly List<Entry> _pending = [];
    private readonly HashSet<Handle> _cancelledDuringFrame = [];
    private readonly List<DomRealm> _windowsRun = [];
    private int _nextId;
    private bool _scheduled;
    private bool _running;
    private int _timerId;

    internal AnimationFrameLane(PageRuntime runtime)
    {
        _runtime = runtime;
    }

    internal double? FrameTime { get; private set; }

    /// <summary>How many frames have run, which a caller waiting for the next one compares.</summary>
    internal long FramesRun { get; private set; }

    /// <summary>Whether a <c>requestAnimationFrame</c> callback is waiting for the next frame.</summary>
    internal bool HasCallbacks => _pending.Count != 0;

    /// <summary>
    /// Queues <paramref name="callback"/> of <paramref name="window"/> for the next frame and answers its cancellation handle.
    /// </summary>
    internal int Request(DomRealm window, ICallable callback)
    {
        var id = ++_nextId;
        _pending.Add(new Entry(new Handle(window, id), callback));
        Refresh();
        return id;
    }

    /// <summary>Drops a queued callback. A handle that <paramref name="window"/> did not get is ignored.</summary>
    /// <remarks>
    /// A cancellation from inside the frame that is running counts too: HTML's "run the animation frame
    /// callbacks" skips an id cancelled by an earlier callback of the same frame, so the running batch is
    /// filtered as it goes rather than settled before it starts.
    /// </remarks>
    internal void Cancel(DomRealm window, int id)
    {
        var handle = new Handle(window, id);
        if (_running)
        {
            _cancelledDuringFrame.Add(handle);
        }

        for (var i = 0; i < _pending.Count; i++)
        {
            if (_pending[i].Handle == handle)
            {
                _pending.RemoveAt(i);
                Refresh();
                return;
            }
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#update-the-rendering.
    /// A document needs frames for either animation updates/events or rAF callbacks, never for a merely
    /// retained paused/filling animation. Withdraw the timer immediately when its last participant leaves.
    /// </summary>
    internal void Refresh()
    {
        if (_running)
        {
            return;
        }

        if (_pending.Count != 0 || _runtime.ExistingAnimations?.NeedsFrames == true)
        {
            Schedule();
        }
        else if (_scheduled)
        {
            _runtime.Engine._webApi?.Timers?.Cancel(_timerId);
            _scheduled = false;
        }
    }

    private void Schedule()
    {
        if (_scheduled)
        {
            return;
        }

        var timers = _runtime.Engine._webApi?.Timers;
        if (timers is null)
        {
            // The timer feature is off, which a host can do through ConfigureEngine. Nothing can fire, so
            // nothing is queued; the callback stays pending rather than being dropped silently, and the next
            // request with timers on runs it.
            return;
        }

        // After the queue accepted it, not before: a schedule that threw — a page over the active-timer
        // limit, say — would otherwise leave the lane believing a frame is coming and never ask for another.
        _timerId = timers.Schedule(new TimerEntry(
            timers,
            // Not the running realm: a script of a frame can be the first to ask, and a removed frame's timer does not run.
            _runtime.Engine._mainRealm,
            new Batch(this),
            [],
            (long) _runtime.Options.AnimationFrameInterval.TotalMilliseconds,
            repeat: false,
            _runtime.Engine.CaptureEventLoopRegistration()));

        _scheduled = true;
    }

    private void Run()
    {
        _scheduled = false;

        if (_pending.Count == 0 && _runtime.ExistingAnimations?.NeedsFrames != true)
        {
            return;
        }

        _cancelledDuringFrame.Clear();
        _windowsRun.Clear();

        var now = _runtime.Now;
        FrameTime = now;
        JsValue[] arguments = [JsNumber.Create(now)];

        _running = true;

        try
        {
            if (_runtime.ExistingAnimations is { } animations)
            {
                animations.Update();
            }

            // Animation events precede rAF; callbacks requested by those events belong to this frame.
            while (NextWindow() is { } window)
            {
                _windowsRun.Add(window);
                RunCallbacks(window, arguments);
            }
        }
        finally
        {
            // Nothing else would drop these, and the lane would ask for frames for them without end.
            _pending.RemoveAll(static entry => !entry.Handle.Window.OwningRealm.IsFullyActive);
            FramesRun++;
            FrameTime = null;
            _running = false;
            _cancelledDuringFrame.Clear();
            Refresh();
        }
    }

    /// <summary>
    /// The next document in the order of
    /// <a href="https://html.spec.whatwg.org/multipage/webappapis.html#update-the-rendering">update the rendering</a> that
    /// has callbacks. Asked after each document, because a callback of the page can ask a frame, whose turn is still to come.
    /// </summary>
    private DomRealm? NextWindow()
    {
        var last = _windowsRun.Count != 0 && _windowsRun[^1] is { OwningRealm.IsFullyActive: true } window ? window : null;
        DomRealm? next = null;
        foreach (var entry in _pending)
        {
            var candidate = entry.Handle.Window;
            if (ReferenceEquals(candidate, next) || _windowsRun.Contains(candidate) || !candidate.OwningRealm.IsFullyActive)
            {
                continue;
            }

            if ((last is null || CompareDocuments(last, candidate) < 0) && (next is null || CompareDocuments(candidate, next) < 0))
            {
                next = candidate;
            }
        }

        return next;
    }

    // A document comes after the one that contains it, and the frames of one document come in tree order.
    private static int CompareDocuments(DomRealm first, DomRealm second)
    {
        var left = FramesAround(first);
        var right = FramesAround(second);
        for (var i = 0; i < left.Count && i < right.Count; i++)
        {
            if (!ReferenceEquals(left[i], right[i]))
            {
                return DomNodeMembers.IsBefore(left[i], right[i]) ? -1 : 1;
            }
        }

        return left.Count.CompareTo(right.Count);
    }

    /// <summary>The frame elements that a window is in, the outermost first. The page's own window has none.</summary>
    private static List<Element> FramesAround(DomRealm window)
    {
        List<Element> frames = [];
        for (var context = DomBrowsingContext.Of(window.Document); context?.FrameElement is { } frame; context = context.Parent)
        {
            frames.Add(frame);
        }

        frames.Reverse();
        return frames;
    }

    private void RunCallbacks(DomRealm window, JsValue[] arguments)
    {
        // A callback requesting another callback queues it for the next frame.
        var batch = _pending.FindAll(entry => ReferenceEquals(entry.Handle.Window, window));
        _pending.RemoveAll(entry => ReferenceEquals(entry.Handle.Window, window));
        var realm = window.OwningRealm;
        foreach (var entry in batch)
        {
            if (_cancelledDuringFrame.Contains(entry.Handle) || !realm.IsFullyActive)
            {
                continue;
            }

            try
            {
                try
                {
                    entry.Callback.Call(realm.GlobalObject, arguments);
                }
                finally
                {
                    // HTML invokes an animation frame callback the way it invokes an event listener, so
                    // the same cleanup is owed: the whole batch is one job, and each callback therefore
                    // returns to an empty JavaScript execution context stack, which is a microtask
                    // checkpoint. Without it a reaction the first callback queued would run after the
                    // last callback of the frame.
                    // https://html.spec.whatwg.org/multipage/webappapis.html#clean-up-after-running-script
                    _runtime.Engine.CleanUpAfterRunningScript();
                }
            }
            catch (JavaScriptException exception)
            {
                _runtime.Recorder.Add(
                    PageErrorKind.UncaughtCallbackError,
                    PageRecorder.Diagnostics.Describe(exception.Error, exception),
                    "AnimationFrame");
            }
        }
    }

    /// <summary>What <c>requestAnimationFrame</c> answered, and the window that it answered.</summary>
    private readonly record struct Handle(DomRealm Window, int Id);

    private readonly record struct Entry(Handle Handle, ICallable Callback);

    /// <summary>
    /// What the timer queue calls: one entry per frame, holding the lane rather than any one callback.
    /// </summary>
    private sealed class Batch : ICallable
    {
        private readonly AnimationFrameLane _lane;

        internal Batch(AnimationFrameLane lane)
        {
            _lane = lane;
        }

        public JsValue Call(JsValue thisObject, params JsValue[] arguments)
        {
            _lane.Run();
            return JsValue.Undefined;
        }
    }
}
