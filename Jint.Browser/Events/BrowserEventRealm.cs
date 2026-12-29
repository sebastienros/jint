using System.Runtime.CompilerServices;
using Jint.HtmlParser;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Descriptors.Specialized;
using Jint.WebApi;

namespace Jint.Browser.Events;

/// <summary>
/// Everything the events bridge keeps per engine: the prototype and interface object of each UI event
/// interface, the document's focus state, and the host the activation behaviours hand their default actions
/// to.
/// </summary>
/// <remarks>
/// <para>
/// One engine displays one document — a navigation builds a new engine — so the displayed document's state
/// can live here rather than beside the native document. The same engine may still wrap inert documents
/// made by <c>DOMParser</c> and DOM factories; focus entry points verify the receiver belongs to the displayed
/// document before reading or changing this state. It is stored in a
/// <see cref="ConditionalWeakTable{TKey,TValue}"/> keyed on the engine for the reason
/// <see cref="Dom.DomRealm"/> gives: <c>Engine.HostDefined</c> belongs to the embedder.
/// </para>
/// <para>
/// It is created on demand rather than installed, because a generated prototype member — <c>el.onclick</c>,
/// <c>document.activeElement</c> — has to be able to reach it on an engine that installed the DOM bindings and
/// nothing else. <see cref="Install(Engine)"/> adds only the globals.
/// </para>
/// </remarks>
internal sealed class BrowserEventRealm
{
    private readonly record struct LazyGlobalEntry(Key Key, JsString Name, Func<BrowserEventRealm, JsValue> Factory);
    private static readonly LazyGlobalEntry[] _lazyGlobals = BuildLazyGlobals();

    private static LazyGlobalEntry[] BuildLazyGlobals()
    {
        var entries = new LazyGlobalEntry[BrowserEventInterfaces.All.Length + BrowserHostInterfaces.All.Length];
        var index = 0;
        foreach (var definition in BrowserEventInterfaces.All)
        {
            var captured = definition;
            entries[index++] = new LazyGlobalEntry(
                definition.Name,
                WebApiRegistration.NameOf(definition.Name),
                r => r.InterfaceObjectOf(captured));
        }
        foreach (var host in BrowserHostInterfaces.All)
        {
            var captured = host;
            entries[index++] = new LazyGlobalEntry(
                host.Name,
                WebApiRegistration.NameOf(host.Name),
                r => r.InterfaceObjectOf(captured));
        }
        return entries;
    }

    private readonly ObjectInstance?[] _prototypes;
    private readonly BrowserEventInterfaceObject?[] _interfaceObjects;
    private readonly ObjectInstance?[] _hostPrototypes;
    private readonly Dom.HostInterfaceObject?[] _hostInterfaceObjects;
    private List<PendingActivation>? _pending;
    private ConditionalWeakTable<Element, SelectedCoordinate>? _imageCoordinates;

    private BrowserEventRealm(Engine engine, Realm realm)
    {
        Engine = engine;
        OwningRealm = realm;
        _prototypes = new ObjectInstance?[BrowserEventInterfaces.All.Length];
        _interfaceObjects = new BrowserEventInterfaceObject?[BrowserEventInterfaces.All.Length];
        _hostPrototypes = new ObjectInstance?[BrowserHostInterfaces.All.Length];
        _hostInterfaceObjects = new Dom.HostInterfaceObject?[BrowserHostInterfaces.All.Length];
    }

    /// <summary>The engine every object in this realm belongs to.</summary>
    internal Engine Engine { get; }

    /// <summary>
    /// The realm owning these event constructors and prototypes. Page interaction state remains on
    /// <see cref="Of(Engine)"/>, independently of a node's creation realm.
    /// </summary>
    internal Realm OwningRealm { get; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#dom-document-activeelement — the focused
    /// element, or <see langword="null"/> when focus rests on the body (or on nothing, before a document
    /// exists).
    /// </summary>
    private Element? _focusedElement;
    private Document? _focusDocument;
    private WeakReference<BrowserEventRealm>? _selfRef;
    internal Element? FocusedElement
    {
        get => _focusedElement;
        set
        {
            if (!ReferenceEquals(_focusedElement, value)) SpacePressTarget = null;
            if (_focusDocument is { } previous && previous._browserFocusStore is WeakReference<BrowserEventRealm> slot
                && slot.TryGetTarget(out var store) && ReferenceEquals(store, this)) previous._browserFocusStore = null;
            _focusedElement = value;
            _focusDocument = value?.OwnerDocument;
            if (_focusDocument is { } document)
            {
                document._browserFocusStore = _selfRef ??= new WeakReference<BrowserEventRealm>(this);
            }
        }
    }

    // Native accessibility reads the actual interaction store without creating or touching an Engine.
    // The association is weak and adoption does not silently transfer focus to another document.
    internal static Element? FocusedElementOf(Document? document)
        => document is not null && document._browserFocusStore is WeakReference<BrowserEventRealm> slot && slot.TryGetTarget(out var store)
            && store._focusedElement is { } focused && ReferenceEquals(focused.OwnerDocument, document) ? focused : null;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#dom-document-hasfocus — whether the document's
    /// viewport has the system focus. True for a headless page unless a host says otherwise: there is one
    /// document and nothing else on screen to take focus from it.
    /// </summary>
    internal bool DocumentHasFocus { get; set; } = true;

    internal long FocusUpdateRevision;

    internal bool ActivationIsUserInitiated { get; set; }

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#transient-activation-duration, as in Chromium.</summary>
    private const double TransientActivationMilliseconds = 5000;

    /// <summary>https://html.spec.whatwg.org/multipage/interaction.html#last-activation-timestamp</summary>
    private double _lastActivation = double.PositiveInfinity;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#activation-notification, before the dispatch of an event of a
    /// user that is a press, a key or the end of a touch. One value for the page and its same-origin frames.
    /// </summary>
    internal void NoteUserActivation() => _lastActivation = TimeStamp;

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/interaction.html#transient-activation: a user has used the page in the last few
    /// seconds. Unlike <see cref="ActivationIsUserInitiated"/>, it is still true in a task that a listener queued.
    /// </summary>
    internal bool HasTransientActivation
        => TimeStamp is var now && now >= _lastActivation && now < _lastActivation + TransientActivationMilliseconds;

    /// <summary>
    /// Whether the focused element indicates its focus — the user agent's half of <c>:focus-visible</c>,
    /// to which a text-entry control adds its own (<see cref="FocusController.IsFocusVisible"/>).
    /// </summary>
    /// <remarks>
    /// https://drafts.csswg.org/selectors-4/#the-focus-visible-pseudo leaves the heuristics to the user
    /// agent; these are Chromium's, decided by <see cref="FocusController.Focus"/> and by a key press. Per
    /// engine, like the focused element they describe, and meaningless while nothing is focused.
    /// </remarks>
    internal bool FocusIndicated { get; set; }

    /// <summary>
    /// Whether <see cref="FocusIndicated"/> came from <c>focus({ focusVisible })</c>, which a later key press
    /// does not override.
    /// </summary>
    internal bool FocusIndicationRequested { get; set; }

    /// <summary>
    /// Whether the last focus a user moved was moved with a pointer and no key has been pressed since — what
    /// a script's <c>focus()</c> inherits when the element it takes focus from indicated none.
    /// </summary>
    internal bool LastFocusByPointer { get; set; }

    /// <summary>
    /// The element the last <c>mousedown</c> was dispatched at, which is half of where a <c>click</c> goes.
    /// </summary>
    /// <remarks>
    /// https://w3c.github.io/uievents/#event-type-click — a click is dispatched at the nearest common
    /// inclusive ancestor of the press and the release, so a drag that starts on one element and ends on
    /// another activates the container they share rather than either of them. It is per engine, so a
    /// navigation between a press and a release leaves the new document with no press outstanding.
    /// </remarks>
    internal Element? MousePressTarget { get; set; }

    /// <summary>
    /// The element the pointer was last over, which is what <c>:hover</c> matches with its ancestors.
    /// </summary>
    /// <remarks>
    /// https://html.spec.whatwg.org/multipage/semantics-other.html#selector-hover — the user designates an
    /// element with a pointing device; for a headless page the pointer is wherever the client's last mouse
    /// event put it. Per engine, like <see cref="MousePressTarget"/>, so a navigation starts with nothing
    /// hovered until the next mouse event.
    /// </remarks>
    internal Element? MouseHoverTarget { get; set; }

    /// <summary>The button awaiting Space's keyup activation; changing focus abandons the press.</summary>
    internal Element? SpacePressTarget { get; set; }

    /// <summary>
    /// The touch points currently on the surface, and what the sequence they belong to has already decided.
    /// </summary>
    /// <remarks>
    /// https://w3c.github.io/touch-events/#touchevent-interface — <c>touches</c> and <c>targetTouches</c> are
    /// about every point of contact rather than the one an event is for, so neither can be answered by
    /// anything that lives for one <c>Input.dispatchTouchEvent</c>. Per engine, like
    /// <see cref="MousePressTarget"/> and for the same reason: a navigation in the middle of a gesture leaves
    /// the new document with nothing outstanding. <see langword="null"/> until a touch arrives, which is
    /// every page nobody taps.
    /// </remarks>
    internal TouchSequence? Touches { get; set; }

    /// <summary>
    /// The image button a pointer release landed inside, and where relative to its image, measured from the
    /// hit-test geometry before any listener of that release could run.
    /// </summary>
    /// <remarks>
    /// https://html.spec.whatwg.org/multipage/input.html#image-button-state-(type=image) — the selected
    /// coordinate is read at the activation behaviour, which is after every <c>pointerup</c>,
    /// <c>mouseup</c> and <c>click</c> listener, and any one of them may move the input, adopt it into
    /// another document or take it out of the tree. So the geometry is captured up front and only
    /// <i>promoted</i> to a selected coordinate if the activation actually runs; a release whose click was
    /// cancelled leaves this behind and nothing reads it. It is per engine and lives for one release, like
    /// <see cref="MousePressTarget"/>, which is why it holds no wrapper and pins no document.
    /// </remarks>
    internal (Element Image, int X, int Y)? PendingImagePoint { get; set; }

    /// <summary>
    /// The drag-and-drop operation the mouse is in, or about to start: see <c>InputDispatcher.Drag</c>. Per
    /// engine, like <see cref="MousePressTarget"/>, so a navigation in the middle of a drag ends it.
    /// </summary>
    internal DragOperation? Drag { get; set; }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/input.html#image-button-state-(type=image) — the coordinate
    /// <paramref name="image"/>'s last activation selected, and (0, 0) for a button that has none.
    /// </summary>
    internal (int X, int Y) SelectedImageCoordinate(Element image)
        => _imageCoordinates is not null && _imageCoordinates.TryGetValue(image, out var selected)
            ? (selected.X, selected.Y)
            : (0, 0);

    /// <summary>
    /// What an image button's activation behaviour selected, which stands until that button is activated
    /// again — a <c>FormData</c> constructed from the button long after the click reads exactly this.
    /// </summary>
    /// <remarks>
    /// Per element rather than one slot, because HTML gives every image button a selected coordinate of its
    /// own and a form may hold several; keyed weakly for the reason the wrapper cache is, so a button
    /// dropped by both the tree and script takes its coordinate with it. The default costs no table at all:
    /// the (0, 0) every activation that selected nothing sets is stored as the absence of an entry.
    /// </remarks>
    internal void SelectImageCoordinate(Element image, int x, int y)
    {
        if (x == 0 && y == 0)
        {
            _imageCoordinates?.Remove(image);
            return;
        }

        (_imageCoordinates ??= new ConditionalWeakTable<Element, SelectedCoordinate>()).AddOrUpdate(image, new SelectedCoordinate(x, y));
    }

    /// <summary>
    /// Where an activation behaviour's default action goes — a hyperlink to follow, a form to submit, a file
    /// chooser to open. Replaced by the navigation layer (campaign item R5); until then the default records.
    /// </summary>
    internal BrowserActivationHost ActivationHost { get; set; } = BrowserActivationHost.Recording;

    /// <summary>
    /// What <see cref="BrowserActivationHost.Recording"/> recorded, oldest first. It is the whole of what a
    /// default action does before the navigation layer exists, and it is what a test asserts on.
    /// </summary>
    internal IReadOnlyList<PendingActivation> PendingActivations => (IReadOnlyList<PendingActivation>?) _pending ?? [];

    /// <summary>Adds one recorded default action.</summary>
    internal void Record(PendingActivation activation) => (_pending ??= []).Add(activation);

    /// <summary>
    /// The forms whose <i>firing submission events</i> flag is set
    /// (https://html.spec.whatwg.org/multipage/form-control-infrastructure.html#form-submission-algorithm). A set here and
    /// no field on the form, because only a submission that is running has the flag.
    /// </summary>
    internal HashSet<Element> FormsFiringSubmissionEvents { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The events-bridge state of <paramref name="engine"/>, created on first use.</summary>
    internal static BrowserEventRealm Of(Engine engine)
    {
        var realm = engine._mainRealm;
        if (realm._browserEventRealm is BrowserEventRealm existing)
        {
            return existing;
        }
        return Of(engine, realm);
    }

    internal static BrowserEventRealm Of(Engine engine, Realm realm)
    {
        Dom.DomRealm.Validate(engine, realm);
        if (realm._browserEventRealm is BrowserEventRealm existing)
        {
            return existing;
        }
        existing = new BrowserEventRealm(engine, realm);
        realm._browserEventRealm = existing;
        return existing;
    }

    /// <summary>
    /// The realm behind a receiver, or <see langword="null"/> when the receiver belongs to no engine. Used by
    /// the shape members, which hold the receiver and nothing else.
    /// </summary>
    internal static BrowserEventRealm? Find(JsValue thisObject)
        => thisObject is ObjectInstance instance ? Of(instance.Engine) : null;

    /// <summary>
    /// Installs every UI event interface object — <c>UIEvent</c>, <c>MouseEvent</c>, <c>KeyboardEvent</c>, … —
    /// as a lazy, non-clobbering global.
    /// </summary>
    /// <remarks>
    /// Lazy and non-clobbering for the reasons <see cref="Dom.DomBindings.Install(Engine)"/> gives: an engine that
    /// never mentions <c>WheelEvent</c> must not pay for its prototype, and a name the host's own
    /// configuration already took is the host's.
    /// </remarks>
    internal static void Install(Engine engine)
    {
        ArgumentNullException.ThrowIfNull(engine);
        Install(engine, engine._mainRealm);
    }

    internal static void Install(Engine engine, Realm owningRealm)
    {
        Dom.DomRealm.Validate(engine, owningRealm);
        InstallOn(engine, owningRealm, owningRealm.GlobalObject);
    }

    internal static void InstallOn(Engine engine, Realm owningRealm, ObjectInstance global)
    {
        if (engine is null)
        {
            Throw.ArgumentNullException(nameof(engine));
        }

        var realm = Of(engine, owningRealm);

        foreach (var entry in _lazyGlobals)
        {
            if (global.HasOwnProperty(entry.Name))
            {
                continue;
            }

            global.SetProperty(
                entry.Key,
                new LazyPropertyDescriptor<BrowserEventRealm>(realm, entry.Factory, PropertyFlag.NonEnumerable));
        }
    }

    /// <summary>
    /// The interface's prototype object in this engine, created on first use along with every prototype above
    /// it, so that <c>Object.getPrototypeOf(PointerEvent.prototype) === MouseEvent.prototype</c> holds however
    /// the two were first reached.
    /// </summary>
    internal ObjectInstance PrototypeOf(BrowserEventDefinition definition)
    {
        var existing = _prototypes[definition.Index];
        if (existing is not null)
        {
            return existing;
        }

        var parent = definition.Parent is { } p
            ? PrototypeOf(p)
            : OwningRealm.Intrinsics.Event.PrototypeObject;

        using var scope = new RealmScope(Engine, OwningRealm);
        var prototype = definition.Shape.Instantiate(Engine, parent);

        // Published before the interface object is built, because that object asks for this prototype: the two
        // are mutually referential and one of them has to be visible half-built. Same reasoning as DomRealm's.
        _prototypes[definition.Index] = prototype;

        if (_interfaceObjects[definition.Index] is null)
        {
            var parentInterface = definition.Parent is { } q
                ? (JsValue) InterfaceObjectOf(q)
                : OwningRealm.Intrinsics.Event;

            _interfaceObjects[definition.Index] = new BrowserEventInterfaceObject(this, definition, prototype, parentInterface);
        }

        // The per-realm `constructor` slot, filled with the sanctioned in-place slot replacement: the name is
        // declared by the shape, so the prototype stays in shared-layout mode.
        prototype.DefineOwnPropertyUnchecked(
            "constructor",
            new PropertyDescriptor(_interfaceObjects[definition.Index], PropertyFlag.NonEnumerable));

        return prototype;
    }

    /// <summary>The interface object — the global <c>MouseEvent</c> — in this engine, created on first use.</summary>
    internal BrowserEventInterfaceObject InterfaceObjectOf(BrowserEventDefinition definition)
    {
        PrototypeOf(definition);
        return _interfaceObjects[definition.Index]!;
    }

    /// <summary>
    /// The prototype object of one of the four non-<c>Event</c> interfaces the bridge owns, created on first
    /// use. Its <c>[[Prototype]]</c> is <c>%Object.prototype%</c> and its interface object's is
    /// <c>%Function.prototype%</c>, which is what separates it from <see cref="PrototypeOf(BrowserEventDefinition)"/>.
    /// </summary>
    internal ObjectInstance PrototypeOf(BrowserHostInterface host)
    {
        var existing = _hostPrototypes[host.Index];
        if (existing is not null)
        {
            return existing;
        }

        var construct = host.Construct;
        var prototype = Dom.HostInterfaceObject.Instantiate(
            Engine,
            host.Shape,
            host.Name,
            host.ConstructorLength,
            construct is null ? null : args => construct(this, args),
            out var interfaceObject,
            OwningRealm);

        _hostPrototypes[host.Index] = prototype;
        _hostInterfaceObjects[host.Index] = interfaceObject;
        return prototype;
    }

    /// <summary>The interface object — the global <c>Touch</c> — in this engine, created on first use.</summary>
    internal Dom.HostInterfaceObject InterfaceObjectOf(BrowserHostInterface host)
    {
        PrototypeOf(host);
        return _hostInterfaceObjects[host.Index]!;
    }

    /// <summary>https://w3c.github.io/touch-events/#dom-touch-touch — one contact point.</summary>
    internal JsTouch NewTouch(in TouchState state)
        => new(Engine, PrototypeOf(BrowserHostInterfaces.Touch), state);

    /// <summary>One of a <c>TouchEvent</c>'s three lists.</summary>
    internal JsTouchList NewTouchList(JsTouch[] touches)
        => new(Engine, PrototypeOf(BrowserHostInterfaces.TouchList), touches);

    /// <summary>One <c>DeviceMotionEvent</c> acceleration reading.</summary>
    internal JsDeviceMotionAcceleration NewAcceleration(double? x, double? y, double? z)
        => new(Engine, PrototypeOf(BrowserHostInterfaces.DeviceMotionEventAcceleration), x, y, z);

    /// <summary>One <c>DeviceMotionEvent</c> rotation-rate reading.</summary>
    internal JsDeviceMotionRotationRate NewRotationRate(double? alpha, double? beta, double? gamma)
        => new(Engine, PrototypeOf(BrowserHostInterfaces.DeviceMotionEventRotationRate), alpha, beta, gamma);

    /// <summary>
    /// Builds an event of <paramref name="definition"/> that the engine itself created, so <c>isTrusted</c> is
    /// true — https://dom.spec.whatwg.org/#concept-event-fire step 2.
    /// </summary>
    internal T CreateTrusted<T>(BrowserEventDefinition definition, T instance) where T : Jint.WebApi.Events.JsEvent
    {
        instance.IsTrusted = true;
        instance._prototype = PrototypeOf(definition);
        return instance;
    }

    /// <summary>https://dom.spec.whatwg.org/#inner-event-creation-steps step 3, the event's time stamp.</summary>
    internal double TimeStamp => Engine._webApi?.CurrentHighResolutionTime ?? 0;

    /// <summary>One image button's selected coordinate, a class because a weak table's value is a reference.</summary>
    private sealed record SelectedCoordinate(int X, int Y);
}

/// <summary>What kind of default action an activation behaviour asked its host for.</summary>
internal enum PendingActivationKind
{
    /// <summary>A hyperlink was followed — <c>&lt;a href&gt;</c> or <c>&lt;area href&gt;</c>.</summary>
    Navigation,

    /// <summary>A form was submitted.</summary>
    FormSubmission,

    /// <summary>An <c>&lt;input type=file&gt;</c> asked for its file chooser, with a click or with <c>showPicker()</c>.</summary>
    FileChooser,
}

/// <summary>
/// One default action an activation behaviour asked for and no host carried out — a link that was followed
/// with no navigation layer behind it, a form that was submitted with no submitter, a file chooser nobody
/// answered.
/// </summary>
/// <param name="Kind">Which default action ran.</param>
/// <param name="Target">The URL for a navigation, the form's action for a submission, the input's name for a file chooser.</param>
/// <param name="Detail">The submit button's name, the link's target attribute, or the empty string.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
internal readonly record struct PendingActivation(PendingActivationKind Kind, string Target, string Detail)
{
    public override string ToString() => Kind + " " + Target + (Detail.Length == 0 ? "" : " (" + Detail + ")");
}
