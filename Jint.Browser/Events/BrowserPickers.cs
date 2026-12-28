using Jint.Browser.Dom;
using Jint.HtmlParser;
using Jint.Native;
using Jint.WebApi.DomException;

namespace Jint.Browser.Events;

/// <summary>The pickers of an <c>input</c> and a <c>select</c>: a file chooser, a calendar, a list of options.</summary>
/// <remarks>
/// There is no user interface here. The file chooser is the only picker that something outside the page can answer, so it
/// goes to <see cref="BrowserActivationHost.OpenFileChooser"/>. Every other picker is not supported, and showing it does
/// nothing.
/// </remarks>
internal static class BrowserPickers
{
    /// <summary>
    /// <a href="https://html.spec.whatwg.org/multipage/input.html#dom-input-showpicker">showPicker()</a> of both elements.
    /// </summary>
    /// <remarks>
    /// Two of HTML's checks always pass. <b>Transient activation:</b> a page keeps no record of what a user activated, and
    /// the client that runs it stands in for a user, so nothing is blocked for want of a gesture, as for a popup
    /// (<see cref="Runtime.WindowOpen"/>). <b>The origin of a frame:</b> no script reaches a control in a frame of another
    /// origin (<see cref="Runtime.FrameWindows.CanRunScripts"/>).
    /// </remarks>
    internal static JsValue ShowPicker(DomRealm realm, Element control, string member)
    {
        if (!IsMutable(realm, control))
        {
            return DomFailures.Refuse(realm, member, DomExceptionNames.InvalidState, "The element is disabled or read-only.");
        }

        if (control.LocalName == "select" && !FocusController.IsBeingRendered(realm, control))
        {
            return DomFailures.Refuse(realm, member, DomExceptionNames.NotSupported, "The element is not being rendered.");
        }

        ShowIfApplicable(BrowserEventRealm.Of(realm.Engine), control);
        return JsValue.Undefined;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/input.html#show-the-picker,-if-applicable, also the activation behavior of an
    /// input. The caller has asked whether the control is mutable.
    /// </summary>
    internal static void ShowIfApplicable(BrowserEventRealm realm, Element control)
    {
        if (control.LocalName == "input" && EventDom.InputType(control) == "file")
        {
            realm.ActivationHost.OpenFileChooser(realm, control);
        }
    }

    private static bool IsMutable(DomRealm realm, Element control)
        => !EventDom.Disabled(realm, control)
            && control.GetHtmlState()!.GetInputValueState(realm.NativeReadCheckpoint, realm.CancellationToken)?.ReadOnly != true;
}
