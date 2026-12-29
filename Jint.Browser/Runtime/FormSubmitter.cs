using System.Text;
using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.WebApi.Events;
using Jint.WebApi.Fetch;
using Jint.WebApi.Files;
using Jint.WebApi.Url.Parsing;

namespace Jint.Browser.Runtime;

/// <summary>
/// Runs form submission through the Browser's document fetch and navigation pipeline.
/// </summary>
/// <remarks>
/// The Browser owns successful-control collection, encoding, request recording and navigation scheduling.
/// Native DOM state supplies controls and values; submission does not create a second networking path.
/// </remarks>
internal static class FormSubmitter
{
    /// <summary>
    /// The lower half of the submission algorithm: the entry list with its <c>formdata</c> event, the
    /// encoding, and the navigation the result becomes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The upper half — interactive validation, the <c>submit</c> event and its cancelation — is
    /// <see cref="Events.FormSubmission"/>, and this is only ever reached once that half has let the
    /// submission through. <c>form.submit()</c> reaches it having skipped both, which is the whole of what
    /// distinguishes it from <c>form.requestSubmit()</c> and from a submit button.
    /// </para>
    /// <para>
    /// The reentrancy guard is HTML's <i>constructing entry list</i> flag, and the events half reads the same
    /// one before it fires anything, so a <c>formdata</c> listener that submits its own form again is stopped
    /// before a second <c>submit</c> event rather than after it.
    /// </para>
    /// </remarks>
    /// <param name="runtime">The page runtime the form belongs to.</param>
    /// <param name="form">The form to submit.</param>
    /// <param name="submitter">The element that caused the submission, or <see langword="null"/>.</param>
    internal static void Submit(PageRuntime runtime, Element form, Element? submitter)
    {
        if (runtime.SubmittingForms.Contains(form))
        {
            return;
        }

        Navigate(runtime, form, submitter);
    }

    private static void Navigate(PageRuntime runtime, Element form, Element? submitter)
    {
        // The entry list comes first, whatever the method and the action are: a listener of `formdata` can still change both.
        // It can also take the form out of the page, so the algorithm asks once more.
        var entries = ConstructEntryList(runtime, form, submitter);
        if (entries is null || Events.FormSubmission.CannotNavigate(runtime.Dom, form))
        {
            return;
        }

        var work = new DomReadWork(runtime.Dom.NativeReadCheckpoint, runtime.Dom.CancellationToken);
        work.Check();
        string? Attribute(Element? element, string name) => element is null ? null : work.Attribute(element, name);

        var rawMethod = Attribute(submitter, "formmethod") ?? Attribute(form, "method");
        var method = work.EqualAsciiIgnoreCase(rawMethod, "post") ? "post"
            : work.EqualAsciiIgnoreCase(rawMethod, "dialog") ? "dialog" : "get";

        if (string.Equals(method, "dialog", StringComparison.Ordinal))
        {
            CloseDialog(runtime, form, submitter, work);
            return;
        }

        var action = Attribute(submitter, "formaction") ?? Attribute(form, "action");
        if (string.IsNullOrEmpty(action))
        {
            action = runtime.DocumentUrl;
        }

        var target = PageUrl.Parse(action!, DomDocumentState.BaseUri(form.OwnerDocument!,
            runtime.Engine.Constraints.Check, runtime.Dom.CancellationToken));
        work.Check();
        if (target is null)
        {
            runtime.Recorder.Add(
                PageErrorKind.ReportedError,
                "A form was submitted to '" + action + "', which is not a URL.",
                "form");
            return;
        }

        var enctype = Normalize(Attribute(submitter, "formenctype") ?? Attribute(form, "enctype"));

        var frameTarget = WindowOpen.Target(runtime, form, Attribute(submitter, "formtarget") ?? Attribute(form, "target"));
        var (noopener, noreferrer) = WindowOpen.Relationship(form, frameTarget);

        // Only for the form's own document: that of a frame submits to the page without having to have loaded.
        var history = ReferenceEquals(form.OwnerDocument, runtime.Document) ? HistoryHandling.ReplaceBeforeLoad : HistoryHandling.Auto;

        if (string.Equals(method, "get", StringComparison.Ordinal))
        {
            SubmitAsGet(runtime, target, history, entries, submitter ?? form, frameTarget, noopener, noreferrer);
            return;
        }

        SubmitAsPost(runtime, target, history, entries, enctype, submitter ?? form, frameTarget, noopener, noreferrer);
    }

    /// <summary>
    /// The dialog method of
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm: the nearest ancestor
    /// dialog closes with the coordinate of an image button, or with the value of another one. A form that is in no dialog does
    /// nothing.
    /// </summary>
    private static void CloseDialog(PageRuntime runtime, Element form, Element? submitter, DomReadWork work)
    {
        var ancestor = form.ParentNode;
        while (ancestor is not null and not Element { NamespaceUri: Namespaces.Html, LocalName: "dialog" })
        {
            work.Step();
            ancestor = ancestor.ParentNode;
        }

        if (ancestor is not Element dialog)
        {
            return;
        }

        // Null, which keeps the returnValue of the dialog, when no submit button submitted the form or the button has no value.
        // A listener of the submission can have changed the type of the submitter.
        string? result = null;
        if (submitter is { LocalName: "input" } && HtmlInputTypes.Parse(work.Attribute(submitter, "type")) == HtmlInputType.Image)
        {
            var (x, y) = Events.BrowserEventRealm.Of(runtime.Engine).SelectedImageCoordinate(submitter);
            result = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{x},{y}");
        }
        else if (submitter is not null && Events.BrowserFormDefaults.IsSubmitButton(submitter, work))
        {
            result = work.Attribute(submitter, "value");
        }

        // The events of the dialog belong to its own window, which is that of a frame when the form is in one.
        var realm = runtime.Dom.CreationRealmOf(dialog);
        using var mutation = realm.MutateLayout();
        BrowserDialogState.Of(realm, dialog).Close(realm, result, work);
    }

    /// <summary>
    /// The mutate-action-URL step: the entry list replaces the URL's query, and the request is a plain
    /// <c>GET</c>. A <c>GET</c> submission cannot carry a file, so a file entry contributes its name — which
    /// is what the URL-encoded serializer does with one.
    /// </summary>
    private static void SubmitAsGet(PageRuntime runtime, UrlRecord target, HistoryHandling history, List<FormDataEntry> entries,
        Element source, string frameTarget, bool noopener, bool noreferrer)
    {
        target.Query = FormUrlEncoded.Serialize(UrlEncodedPairs(entries));
        if (WindowOpen.NavigateTarget(runtime, frameTarget, noopener,
            WindowOpen.Navigation(runtime, target.Serialize(), noreferrer))) return;
        runtime.Page.RequestNavigation(
            target.Serialize(),
            history,
            reason: PageNavigationReason.FormSubmissionGet,
            sourceElement: runtime.Dom.ExistingNavigation is null ? null : runtime.Dom.WrapNode(source),
            userInitiated: Events.BrowserEventRealm.Of(runtime.Engine).ActivationIsUserInitiated,
            referrer: noreferrer ? "" : null);
    }

    private static void SubmitAsPost(PageRuntime runtime, UrlRecord target, HistoryHandling history, List<FormDataEntry> entries,
        string enctype, Element source, string frameTarget, bool noopener, bool noreferrer)
    {
        byte[] body;
        string contentType;

        if (string.Equals(enctype, "multipart/form-data", StringComparison.Ordinal))
        {
            var boundary = MultipartBoundary();
            body = MultipartFormData.Serialize(entries, boundary);
            contentType = "multipart/form-data; boundary=" + boundary;
        }
        else if (string.Equals(enctype, "text/plain", StringComparison.Ordinal))
        {
            body = Encoding.UTF8.GetBytes(PlainText(entries));
            contentType = "text/plain;charset=UTF-8";
        }
        else
        {
            body = Encoding.UTF8.GetBytes(FormUrlEncoded.Serialize(UrlEncodedPairs(entries)));
            contentType = "application/x-www-form-urlencoded;charset=UTF-8";
        }

        if (WindowOpen.NavigateTarget(runtime, frameTarget, noopener,
            WindowOpen.Navigation(runtime, target.Serialize(), noreferrer, body: body, contentType: contentType))) return;

        JsFormData? formData = null;
        if (runtime.Dom.ExistingNavigation is not null)
        {
            formData = NewFormData(runtime.Dom.OwningRealm, entries);
        }
        runtime.Page.RequestFormPost(target.Serialize(), history, body, contentType,
            source: formData is null ? null : runtime.Dom.WrapNode(source),
            formData: formData,
            userInitiated: Events.BrowserEventRealm.Of(runtime.Engine).ActivationIsUserInitiated,
            referrer: noreferrer ? "" : null);
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#constructing-the-form-data-set,
    /// including the <c>formdata</c> event a script may amend the result in.
    /// </summary>
    internal static List<FormDataEntry>? ConstructEntryList(PageRuntime runtime, Element form, Element? submitter)
    {
        if (!runtime.SubmittingForms.Add(form))
        {
            return null;
        }

        var entries = new List<FormDataEntry>();

        try
        {
            foreach (var element in HtmlFormOwner.ControlsOf(form, runtime.Dom.NativeReadCheckpoint, runtime.CustomElementsIfCreated, runtime.Dom.CancellationToken))
            {
                Append(runtime, entries, element, submitter);
            }

            return FireFormData(runtime, form, entries);
        }
        finally
        {
            runtime.SubmittingForms.Remove(form);
        }
    }

    private static void Append(PageRuntime runtime, List<FormDataEntry> entries, Element element, Element? submitter)
    {
        var realm = runtime.Dom;
        var work = new DomReadWork(realm.NativeReadCheckpoint, realm.CancellationToken);
        work.Check();
        for (var parent = element.ParentNode; parent is not null; parent = parent.ParentNode)
        {
            work.Step();
            if (parent is Element { NamespaceUri: Namespaces.Html, LocalName: "datalist" }) return;
        }
        if (element is not { NamespaceUri: Namespaces.Html, LocalName: "input" or "button" or "select" or "textarea" }
            || HtmlDisabledness.GetState(element, realm.NativeReadCheckpoint, realm.CancellationToken) == HtmlDisabledState.Disabled)
            return;
        if (element.LocalName == "button" && !ReferenceEquals(element, submitter)) return;
        var rawName = work.Attribute(element, "name");
        var name = rawName is null ? null : UrlCharacters.ToScalarValueString(rawName);
        if (element.LocalName == "input")
        {
            var type = HtmlInputTypes.Parse(work.Attribute(element, "type"));
            switch (type)
            {
                case HtmlInputType.Submit or HtmlInputType.Reset or HtmlInputType.Button:
                    if (!ReferenceEquals(element, submitter)) return;
                    break;
                case HtmlInputType.Checkbox or HtmlInputType.Radio:
                    if (!HtmlCheckableState.Get(element, realm.NativeReadCheckpoint, realm.CancellationToken)!.Checked) return;
                    break;
                case HtmlInputType.Image:
                    if (ReferenceEquals(element, submitter))
                    {
                        var prefix = string.IsNullOrEmpty(name) ? "" : name + ".";
                        var (x, y) = Events.BrowserEventRealm.Of(runtime.Engine).SelectedImageCoordinate(element);
                        entries.Add(new FormDataEntry(prefix + "x", JsString.Create(x.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                        entries.Add(new FormDataEntry(prefix + "y", JsString.Create(y.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                    }
                    return;
                case HtmlInputType.File:
                    if (string.IsNullOrEmpty(name)) return;
                    var files = Dom.Files.FileTransferRealm.Of(runtime.Engine).InputFiles(element, false);
                    if (files is { Length: > 0 })
                    {
                        foreach (var file in files.Files)
                        {
                            work.Step();
                            entries.Add(new FormDataEntry(name, file));
                        }
                    }
                    else entries.Add(new FormDataEntry(name, EmptyFile(runtime.Dom.CreationRealmOf(element).OwningRealm)));
                    return;
            }
            if (string.IsNullOrEmpty(name)) return;
            var value = element.GetHtmlState()!.GetInputValueState(realm.NativeReadCheckpoint, realm.CancellationToken)!
                .GetValue(realm.NativeReadCheckpoint, realm.CancellationToken);
            // HTML's value-for-submission uses the UA label only when the submit value attribute is absent.
            if (type == HtmlInputType.Submit && work.Attribute(element, "value") is null) value = "Submit";
            if (type == HtmlInputType.Hidden && work.EqualAsciiIgnoreCase(name, "_charset_")) value = "UTF-8";
            entries.Add(StringEntry(name, value));
            AppendDirection(realm, entries, element, work);
            return;
        }
        if (string.IsNullOrEmpty(name)) return;
        if (element.LocalName == "select")
        {
            var context = HtmlSelectWorkContext.Create(realm.NativeReadCheckpoint, realm.CancellationToken);
            var options = element.GetHtmlState()!.GetSelectStateWithWork(context, realm.CancellationToken)!
                .SelectedOptions.SnapshotWithWork(context, realm.CancellationToken);
            work.Check();
            foreach (var option in options)
            {
                work.Step();
                if (!HtmlDisabledness.IsOptionDisabled(option, realm.NativeReadCheckpoint, realm.CancellationToken))
                    entries.Add(StringEntry(name, option.GetHtmlState()!.GetOptionStateWithWork(context, realm.CancellationToken)!
                        .GetValueWithWork(context, realm.CancellationToken)));
            }
            return;
        }
        if (element.LocalName == "textarea")
        {
            entries.Add(StringEntry(name, DomTextAreaMembers.Value(realm, element)));
            AppendDirection(realm, entries, element, work);
            return;
        }
        entries.Add(StringEntry(name, work.Attribute(element, "value") ?? ""));
    }

    private static void AppendDirection(DomRealm realm, List<FormDataEntry> entries, Element element, DomReadWork work)
    {
        // HTML entry-list construction step 5.11: dirname follows the control's value.
        if (HtmlDirectionality.IsAutoDirectionalityControl(element, realm.NativeReadCheckpoint, realm.CancellationToken)
            && work.Attribute(element, "dirname") is { Length: > 0 } name)
            entries.Add(StringEntry(UrlCharacters.ToScalarValueString(name),
                HtmlDirectionality.Of(element, realm.NativeReadCheckpoint, realm.CancellationToken)));
    }

    /// <summary>
    /// Step 6: a <c>formdata</c> event carrying a <c>FormData</c> over the entries, which a listener may
    /// add to, delete from or rewrite before the request is built.
    /// </summary>
    private static List<FormDataEntry> FireFormData(PageRuntime runtime, Element form, List<FormDataEntry> entries)
    {
        if (runtime.Dom.WrapNode(form) is not { } target)
        {
            return entries;
        }

        // Both belong to the window of the form, which is that of a frame when the form is in one.
        var realm = target.DomRealm.OwningRealm;
        var formData = NewFormData(realm, entries);
        var events = Events.BrowserEventRealm.Of(runtime.Engine, realm);
        PageEvents.Dispatch(runtime, target, events.CreateTrusted(
            Events.BrowserEventInterfaces.FormDataEvent,
            new Events.JsFormDataEvent(
                runtime.Engine,
                JsString.Create("formdata"),
                new EventInit(Bubbles: true, Cancelable: false, Composed: false),
                events.TimeStamp,
                formData)));

        // The list the listeners left behind, which is the one the request is built from.
        return [.. formData.Entries];
    }

    private static JsFormData NewFormData(Realm realm, List<FormDataEntry> entries)
    {
        var formData = new JsFormData(realm.GlobalObject.Engine) { _prototype = realm.Intrinsics.FormData.PrototypeObject };
        formData.Entries.AddRange(entries);
        return formData;
    }

    private static JsFile EmptyFile(Realm realm)
        => new(realm.GlobalObject.Engine, ReadOnlyMemory<byte>.Empty, "application/octet-stream", "", 0)
        {
            _prototype = realm.Intrinsics.File.PrototypeObject,
        };

    private static FormDataEntry StringEntry(string name, string value)
        => new(name, JsString.Create(UrlCharacters.ToScalarValueString(value)));

    private static List<FormUrlEncodedEntry> UrlEncodedPairs(List<FormDataEntry> entries)
    {
        var pairs = new List<FormUrlEncodedEntry>(entries.Count);

        foreach (var entry in entries)
        {
            pairs.Add(new FormUrlEncodedEntry(NormalizeNewlines(entry.Name), NormalizeNewlines(Text(entry.Value))));
        }

        return pairs;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#text/plain-encoding-algorithm.
    /// </summary>
    private static string PlainText(List<FormDataEntry> entries)
    {
        var builder = new StringBuilder();

        foreach (var entry in entries)
        {
            builder.Append(NormalizeNewlines(entry.Name)).Append('=').Append(NormalizeNewlines(Text(entry.Value))).Append("\r\n");
        }

        return builder.ToString();
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#converting-an-entry-list-to-a-list-of-name-value-pairs
    /// Normalize CR and LF only, including file names in these text encodings. The multipart serializer
    /// owns its separate normalization rules, which preserve file bytes and do not normalize file names.
    /// </summary>
    private static string NormalizeNewlines(string value)
        => value.AsSpan().IndexOfAny('\r', '\n') < 0
            ? value
            : value.Replace("\r\n", "\n", StringComparison.Ordinal)
                .Replace('\r', '\n')
                .Replace("\n", "\r\n", StringComparison.Ordinal);

    /// <summary>A file in a text encoding contributes its name, which is what the standard says.</summary>
    private static string Text(JsValue value)
        => value is JsFile file ? file.Name : value.ToString();

    private static string Normalize(string? enctype)
    {
        var value = enctype?.Trim().ToLowerInvariant();
        return value switch
        {
            "multipart/form-data" => "multipart/form-data",
            "text/plain" => "text/plain",
            _ => "application/x-www-form-urlencoded",
        };
    }

    /// <summary>
    /// A boundary no body can contain: the Fetch Standard's own shape, dashes and 32 random digits.
    /// </summary>
    private static string MultipartBoundary()
    {
        var builder = new StringBuilder("----JintBrowserFormBoundary", 27 + 32);
        var bytes = new byte[16];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);

        foreach (var b in bytes)
        {
            builder.Append(b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }
}
