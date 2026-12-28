namespace Jint.HtmlParser;

/// <summary>The stable native HTML view of an element.</summary>
internal sealed class HtmlElementState
{
    internal HtmlElementState(Element element) => Element = element;

    internal Element Element { get; }
    internal Element? FormOwner => HtmlFormState.GetOwner(Element);
    private HtmlInputCheckedState? _checkedState;
    internal HtmlInputCheckedState? CheckedState
    {
        get
        {
            var work = new HtmlCheckedWork(Element.OwnerDocument?.CheckedWorkProbe, default);
            return GetCheckedState(ref work);
        }
    }
    internal HtmlInputCheckedState? GetCheckedState(Action<int>? checkpoint, CancellationToken token)
    {
        var work = new HtmlCheckedWork(Element.OwnerDocument?.CheckedWorkProbe, checkpoint, token);
        var wasWarm = _checkedState is not null;
        var result = GetCheckedState(ref work);
        if (wasWarm || result is null) work.Finish();
        return result;
    }
    internal HtmlInputCheckedState? GetCheckedState(ref HtmlCheckedWork work)
    {
        work.Check();
        if (Element is not { NamespaceUri: Namespaces.Html, LocalName: "input" }) return null;
        if (_checkedState is not null) return _checkedState;
        var prepared = new HtmlInputCheckedState(Element, ref work);
        work.Finish();
        return _checkedState = prepared;
    }
    internal HtmlInputCheckedState? ExistingCheckedState => _checkedState;

    private HtmlInputValueState? _inputValue;
    internal HtmlInputValueState? InputValue => GetInputValueState(default);
    internal HtmlInputValueState? GetInputValueState(CancellationToken token)
        => GetInputValueState(null, token);
    internal HtmlInputValueState? GetInputValueState(Action<int>? checkpoint, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Element is not { NamespaceUri: Namespaces.Html, LocalName: "input" }) return null;
        if (_inputValue is not null) { checkpoint?.Invoke(1); token.ThrowIfCancellationRequested(); return _inputValue; }
        return _inputValue ??= new HtmlInputValueState(Element, null, checkpoint, token);
    }
    internal HtmlInputValueState? ExistingInputValue => _inputValue;
    internal void InitializeInputValue(HtmlInputValueState prepared)
    {
        if (_inputValue is null) _inputValue = prepared;
        else _inputValue.InitializeFrom(prepared);
    }

    private HtmlTextAreaState? _textArea;
    internal HtmlTextAreaState? TextArea => Element is { NamespaceUri: Namespaces.Html, LocalName: "textarea" }
        ? _textArea ??= new HtmlTextAreaState(Element) : null;
    internal HtmlTextAreaState? ExistingTextArea => _textArea;

    // https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#user-validity: an input, a textarea and a
    // select have it, each in its own state. Reading it creates none.
    internal bool UserValidity
        => _inputValue?.UserValidity ?? _textArea?.UserValidity ?? _select?.UserValidity ?? false;

    internal void SetUserValidity(bool value, Action<int>? checkpoint, CancellationToken token)
    {
        GetInputValueState(checkpoint, token)?.SetUserValidity(value);
        TextArea?.SetUserValidity(value);
        GetSelectState(checkpoint, token)?.SetUserValidity(value);
    }

    internal bool SelectedContentDisabled { get; set; }

    // HTML §6.12's popover visibility state and opened in popover mode, which HtmlPopoverState sets and
    // :popover-open reads (https://html.spec.whatwg.org/multipage/popover.html#popover-visibility-state).
    internal bool PopoverShowing;
    internal HtmlPopoverMode PopoverOpenedMode;

    private HtmlSelectState? _select;
    internal HtmlSelectState? Select => GetSelectState(default);
    internal HtmlSelectState? GetSelectState(CancellationToken token)
        => GetSelectStateWithWork((HtmlSelectWorkContext?) null, token);
    internal HtmlSelectState? GetSelectStateWithWork(HtmlSelectWorkContext? context, CancellationToken token)
    {
        var result = Element is { NamespaceUri: Namespaces.Html, LocalName: "select" }
            ? _select ??= new HtmlSelectState(Element, context, token) : null;
        HtmlSelectWork.Check(context, token);
        return result;
    }
    internal HtmlSelectState InitializeSelect(HtmlSelectMetadata metadata)
    {
        if (_select is null) _select = new HtmlSelectState(Element, metadata);
        else _select.ApplyMetadata(metadata);
        return _select;
    }
    internal HtmlSelectState? ExistingSelect => _select;
    private HtmlOptionState? _option;
    internal HtmlOptionState? Option => GetOptionState(default);
    internal HtmlOptionState? GetOptionState(CancellationToken token)
        => GetOptionStateWithWork((HtmlSelectWorkContext?) null, token);
    internal HtmlOptionState? GetOptionStateWithWork(HtmlSelectWorkContext? context, CancellationToken token)
    {
        var result = Element is { NamespaceUri: Namespaces.Html, LocalName: "option" }
            ? _option ??= new HtmlOptionState(Element, context, token) : null;
        HtmlSelectWork.Check(context, token);
        return result;
    }
    internal HtmlOptionState InitializeOption(HtmlOptionMetadata metadata)
    {
        if (_option is null) _option = new HtmlOptionState(Element, metadata);
        else _option.ApplyMetadata(metadata);
        return _option;
    }
    internal HtmlOptionState? ExistingOption => _option;

    private HtmlScriptState? _script;
    internal HtmlScriptState? Script => Element is { NamespaceUri: Namespaces.Html, LocalName: "script" }
        ? _script ??= new HtmlScriptState() : null;

    private bool _firstLegendKnown;
    private Element? _firstLegend;

    internal HtmlDisabledState GetDisabledState(CancellationToken cancellationToken)
        => HtmlDisabledness.GetState(Element, cancellationToken);

    internal HtmlDisabledState GetDisabledStateWithWork(HtmlSelectWorkContext? context, CancellationToken token)
        => HtmlDisabledness.GetStateWithWork(Element, context, token);

    internal Element? FirstLegend(ref HtmlDisabledWork work)
    {
        if (_firstLegendKnown)
        {
            return _firstLegend;
        }

        Element? found = null;
        for (var child = Element.FirstChild; child is not null; child = child.NextSibling)
        {
            work.Step();
            if (child is Element { NamespaceUri: Namespaces.Html, LocalName: "legend" } legend)
            {
                found = legend;
                break;
            }
        }

        // A canceled scan cannot publish a result, including a known-null result.
        work.Check();
        _firstLegend = found;
        _firstLegendKnown = true;
        return found;
    }

    internal void InvalidateFirstLegend()
    {
        _firstLegend = null;
        _firstLegendKnown = false;
    }

    internal HtmlSelectState? GetSelectState(Action<int>? checkpoint, CancellationToken token)
    {
        var context = HtmlSelectWorkContext.Create(checkpoint, token);
        context?.Check();
        var result = GetSelectStateWithWork(context, token);
        HtmlSelectWork.Check(context, token);
        return result;
    }
    internal HtmlOptionState? GetOptionState(Action<int>? checkpoint, CancellationToken token)
    {
        var context = HtmlSelectWorkContext.Create(checkpoint, token);
        context?.Check();
        var result = GetOptionStateWithWork(context, token);
        HtmlSelectWork.Check(context, token);
        return result;
    }
}
