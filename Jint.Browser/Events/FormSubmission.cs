using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.CustomElements;
using Jint.Browser.Runtime;
using Jint.Native;
using Jint.Runtime;
using Jint.WebApi.DomException;
using Jint.WebApi.Events;

namespace Jint.Browser.Events;

/// <summary>
/// The upper half of HTML's form submission and form reset: the constraint validation that can refuse a
/// submission, the <c>submit</c> and <c>reset</c> events, and the hand-off of whatever survives them.
/// <para>
/// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// The split with <see cref="Runtime.FormSubmitter"/> is the one HTML itself draws. Everything up to and
/// including "if the event was canceled, return" is here, because it is events; everything after it — the
/// entry list with its <c>formdata</c> event, the encoding, the request, the navigation — is the runtime's,
/// reached through <see cref="BrowserActivationHost.SubmitForm"/>. That is also why the two halves can be
/// tested apart, and why a binding-only engine with no page still fires a correct <c>submit</c> event and
/// records that a submission was asked for.
/// </para>
/// <para>
/// <b>Order matters and is the specification's.</b> Interactive validation is step 4.5 and the <c>submit</c>
/// event is step 4.7, so a form whose constraints fail never fires <c>submit</c> at all —
/// <c>form.submit()</c> skips both, which is the whole of what distinguishes it from
/// <c>form.requestSubmit()</c> and from a submit button.
/// </para>
/// </remarks>
internal static class FormSubmission
{
    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#concept-form-submit — validate,
    /// fire the <c>submit</c> event and, if nothing refused it, hand the form to the runtime.
    /// </summary>
    /// <param name="realm">The binding realm the form belongs to.</param>
    /// <param name="form">The form owner, or <see langword="null"/> when the button has none — in which case
    /// nothing happens at all, which is what a submit button outside a form does.</param>
    /// <param name="submitter">The button that started it, or <see langword="null"/> for the form itself.</param>
    internal static void Submit(DomRealm realm, Element? form, Element? submitter)
    {
        if (form is null || CannotNavigate(realm, form) || IsConstructingEntryList(realm, form))
        {
            return;
        }

        // A listener of `submit` or of `invalid` that submits the same form again, or clicks its button, must not start
        // a second submission inside this one.
        var firing = BrowserEventRealm.Of(realm.Engine).FormsFiringSubmissionEvents;
        if (!firing.Add(form))
        {
            return;
        }

        bool shouldContinue;
        try
        {
            SetUserValidity(realm, form);
            shouldContinue = Validate(realm, form, submitter) && FireSubmit(realm, form, submitter);
        }
        finally
        {
            firing.Remove(form);
        }

        if (shouldContinue)
        {
            SubmitWithoutEvent(realm, form, submitter);
        }
    }

    /// <summary>
    /// A submission counts as the user's word on every control of the form, also when it does not validate them, so that
    /// <c>:user-invalid</c> matches the ones that fail.
    /// </summary>
    private static void SetUserValidity(DomRealm realm, Element form)
    {
        using var mutation = realm.MutateLayout();

        // Setting it is a change of the document, which the walk over the document does not outlive.
        Element[] controls = [.. HtmlFormOwner.ControlsOf(form, realm.NativeReadCheckpoint, token: realm.CancellationToken,
            customElements: CustomElementRegistry.Of(realm.Engine))];
        foreach (var control in controls)
        {
            control.GetHtmlState()?.SetUserValidity(realm.NativeReadCheckpoint, realm.CancellationToken);
        }
    }

    /// <summary>Fires <c>submit</c> at the form. <see langword="false"/> when a listener canceled it.</summary>
    private static bool FireSubmit(DomRealm realm, Element form, Element? submitter)
    {
        var target = realm.WrapNode(form);
        var eventRealm = BrowserEventRealm.Of(realm.Engine, target.DomRealm.OwningRealm);

        var submitEvent = eventRealm.CreateTrusted(
            BrowserEventInterfaces.SubmitEvent,
            new JsSubmitEvent(
                realm.Engine,
                JsString.Create("submit"),
                new EventInit(Bubbles: true, Cancelable: true, Composed: false),
                eventRealm.TimeStamp,
                submitter is null ? JsValue.Null : realm.WrapNode(submitter)));

        return target.DispatchEvent(submitEvent);
    }

    /// <summary>
    /// The lower half on its own: <c>form.submit()</c> submits without validating and without firing
    /// <c>submit</c> at all.
    /// </summary>
    internal static void SubmitWithoutEvent(DomRealm realm, Element form, Element? submitter)
    {
        // Also after the event: a listener can take the form out of the page.
        if (CannotNavigate(realm, form))
        {
            return;
        }

        var eventRealm = BrowserEventRealm.Of(realm.Engine);
        eventRealm.ActivationHost.SubmitForm(eventRealm, form, submitter);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-form-requestsubmit — submit
    /// as if <paramref name="submitterValue"/> had been clicked, validating first that it really is a submit
    /// button of this form.
    /// </summary>
    internal static void RequestSubmit(DomRealm realm, Element form, JsValue submitterValue)
    {
        if (submitterValue.IsNullOrUndefined())
        {
            Submit(realm, form, submitter: null);
            return;
        }

        if (submitterValue is not DomNodeObject { Node: Element candidate } || !IsSubmitButton(candidate))
        {
            Throw.TypeError(realm.OwningRealm, "Failed to execute 'requestSubmit' on 'HTMLFormElement': The specified element is not a submit button.");
            return;
        }

        if (!ReferenceEquals(HtmlFormOwner.Of(candidate), form))
        {
            // A NotFoundError DOMException, which is what the standard says and what a browser raises; the
            // wrong-kind refusal above is the TypeError, and the two are different on purpose.
            var exception = realm.OwningRealm.Intrinsics.DomException.CreateException(
                DomExceptionNames.NotFound,
                "Failed to execute 'requestSubmit' on 'HTMLFormElement': The specified element is not owned by this form element.");

            var location = realm.Engine._lastSyntaxElement?.Location ?? default;
            Throw.JavaScriptException(realm.Engine, exception, in location);
            return;
        }

        Submit(realm, form, candidate);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#concept-form-reset — fire the
    /// cancelable <c>reset</c> event and, if it survives, run the reset algorithm on every control.
    /// </summary>
    internal static void Reset(DomRealm realm, Element? form)
    {
        using var mutation = realm.MutateLayout();
        if (form is null)
        {
            return;
        }

        var target = realm.WrapNode(form);
        var events = target.DomRealm.OwningRealm.Intrinsics.Event;

        var resetEvent = events.CreateTrustedEvent(
            JsString.Create("reset"),
            new EventInit(Bubbles: true, Cancelable: true, Composed: false));

        if (target.DispatchEvent(resetEvent))
        {
            BrowserFormReset.Reset(realm, form);
            Dom.Files.FileTransferRealm.Of(realm.Engine).ResetForm(form);
        }
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#interactively-validate-the-constraints:
    /// collect the controls that do not satisfy their constraints, fire <c>invalid</c> at each, and refuse the
    /// submission when there was one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>novalidate</c> on the form and <c>formnovalidate</c> on the submitter both skip the whole step, which
    /// is the half a page's behaviour most often depends on.
    /// </para>
    /// <para>
    /// The <c>invalid</c> events are fired at every failing control before the refusal, not instead of it: the
    /// algorithm's step is "fire an event named <c>invalid</c> at each", and a page listens to them to render
    /// its own messages. They are cancelable, and cancelling one changes nothing — HTML uses the canceled flag
    /// only to decide whether the user agent reports the problem itself, and there is nothing here to report
    /// with.
    /// </para>
    /// </remarks>
    private static bool Validate(DomRealm realm, Element form, Element? submitter)
    {
        if (form.HasContentAttribute("novalidate") || submitter?.HasContentAttribute("formnovalidate") == true)
        {
            return true;
        }

        return CheckValidity(realm, form);
    }

    /// <summary>HTML form.checkValidity(): validate owned controls even when submission validation is bypassed.</summary>
    /// <remarks>https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#dom-cva-checkvalidity</remarks>
    internal static bool CheckValidity(DomRealm realm, Element form)
    {
        List<Element>? invalid = null;

        // https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#statically-validate-the-constraints:
        foreach (var element in HtmlFormOwner.ControlsOf(form, realm.NativeReadCheckpoint, token: realm.CancellationToken,
            customElements: CustomElementRegistry.Of(realm.Engine)))
        {
            if (!BrowserControlValidation.WillValidate(realm, element)
                || BrowserControlValidation.Read(realm, element).IsValid)
            {
                continue;
            }

            (invalid ??= []).Add(element);
        }

        if (invalid is null)
        {
            return true;
        }

        foreach (var control in invalid)
        {
            var ev = realm.OwningRealm.Intrinsics.Event.CreateTrustedEvent(
                JsString.Create("invalid"),
                new EventInit(Bubbles: false, Cancelable: true, Composed: false));

            realm.WrapNode(control).DispatchEvent(ev);
        }

        return false;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/links.html#cannot-navigate, for a form: one that is in no document, or in one
    /// that is not fully active, does not submit. The submission algorithm asks again after each event it fires.
    /// </summary>
    /// <remarks>An engine without a page shows no document, and a submission there is only recorded.</remarks>
    internal static bool CannotNavigate(DomRealm realm, Element form)
        => !ShadowTree.IsConnected(form, realm.CancellationToken)
            || PageRuntime.Find(realm.Engine) is not null && !PageRuntime.IsFullyActive(realm.Engine, form.OwnerDocument);

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#constructing-the-form-data-set
    /// step 1's flag, read as the submission algorithm's own step 1: a <c>formdata</c> listener that submits
    /// the same form again must not recurse. The runtime owns the flag because it owns the entry list.
    /// </summary>
    private static bool IsConstructingEntryList(DomRealm realm, Element form)
        => PageRuntime.Find(realm.Engine)?.SubmittingForms.Contains(form) == true;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/forms.html#concept-submit-button — a button or input whose type
    /// makes it submit its form.
    /// </summary>
    internal static bool IsSubmitButton(Element element)
        => BrowserFormDefaults.IsSubmitButton(element);

}
