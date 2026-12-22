using Jint.Browser.Dom;
using Jint.HtmlParser;

namespace Jint.Browser.Events;

/// <summary>
/// HTML's <a href="https://html.spec.whatwg.org/multipage/interaction.html#toggle-task-tracker">toggle task tracker</a>:
/// the one queued <c>toggle</c> task an element has, so transitions made before it runs are heard once, with the
/// earliest old state and the latest new state.
/// </summary>
/// <remarks>
/// A dialog's and a popover's toggle task (https://html.spec.whatwg.org/multipage/interactive-elements.html#queue-a-dialog-toggle-event-task,
/// https://html.spec.whatwg.org/multipage/popover.html#queue-a-popover-toggle-event-task) both remove the task still
/// queued and queue a new one; here the superseded task runs and finds it is no longer the tracker's, which gives the
/// final event the position of the latest transition among the tasks queued in between.
/// </remarks>
internal sealed class ToggleTaskTracker
{
    private Pending? _pending;

    /// <summary>Queues the element task that fires <c>toggle</c> at <paramref name="element"/>.</summary>
    internal void Queue(DomRealm realm, Element element, string oldState, string newState, Element? source = null)
    {
        if (_pending is { } previous) oldState = previous.OldState;
        var pending = new Pending(oldState, newState);
        _pending = pending;
        var wrapper = realm.WrapNode(element);
        var sourceWrapper = source is null ? null : realm.WrapNode(source);
        realm.Engine.Tasks.Post(() =>
        {
            if (!ReferenceEquals(_pending, pending)) return;
            _pending = null;
            wrapper.DispatchEvent(JsToggleEvent.CreateTrusted(wrapper.DomRealm, "toggle", pending.OldState, pending.NewState, cancelable: false, sourceWrapper));
        });
    }

    private sealed class Pending(string oldState, string newState)
    {
        internal readonly string OldState = oldState;
        internal readonly string NewState = newState;
    }
}
