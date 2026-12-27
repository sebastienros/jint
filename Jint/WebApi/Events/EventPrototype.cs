#if NET8_0_OR_GREATER
using Jint.Native;
using Jint.Native.Array;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;

namespace Jint.WebApi.Events;

/// <summary>
/// <c>Event.prototype</c> — the interface prototype object.
/// <para>
/// https://dom.spec.whatwg.org/#interface-event
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// Every attribute is an accessor here rather than an own property of the instance, as WebIDL specifies
/// attributes; each brand-checks its receiver and raises a <c>TypeError</c> for anything that is not an
/// <c>Event</c> — including <c>Event.prototype</c> itself, which is not one.
/// </para>
/// <para>
/// https://webidl.spec.whatwg.org/#es-constants defines the constants one after another in the order the IDL
/// declares them, and that order is observable, so they are declared below in it and
/// <c>PreserveDeclarationOrder</c> keeps the generator from sorting them by name.
/// </para>
/// </remarks>
[JsObject(UseShape = true, PreserveDeclarationOrder = true)]
internal sealed partial class EventPrototype : Prototype
{
    [JsProperty(Name = "constructor", Flags = PropertyFlag.NonEnumerable)]
    private readonly EventConstructor _constructor;

    [JsSymbol("ToStringTag", Flags = PropertyFlag.Configurable)]
    private static readonly JsString EventToStringTag = new("Event");

    [JsProperty(Name = "NONE", Flags = PropertyFlag.OnlyEnumerable)] private static readonly JsNumber None = JsNumber.Create(JsEvent.PhaseNone);
    [JsProperty(Name = "CAPTURING_PHASE", Flags = PropertyFlag.OnlyEnumerable)] private static readonly JsNumber CapturingPhase = JsNumber.Create(JsEvent.PhaseCapturing);
    [JsProperty(Name = "AT_TARGET", Flags = PropertyFlag.OnlyEnumerable)] private static readonly JsNumber AtTarget = JsNumber.Create(JsEvent.PhaseAtTarget);
    [JsProperty(Name = "BUBBLING_PHASE", Flags = PropertyFlag.OnlyEnumerable)] private static readonly JsNumber BubblingPhase = JsNumber.Create(JsEvent.PhaseBubbling);

    internal EventPrototype(
        Engine engine,
        Realm realm,
        EventConstructor constructor,
        ObjectPrototype objectPrototype) : base(engine, realm)
    {
        _prototype = objectPrototype;
        _constructor = constructor;
    }

    protected override void Initialize()
    {
        CreateProperties_Generated();
        CreateSymbols_Generated();
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-type
    /// </summary>
    [JsAccessor("type", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsString TypeGet(JsValue thisObject) => Brand(thisObject).EventType;

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-target
    /// </summary>
    [JsAccessor("target", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsValue TargetGet(JsValue thisObject) => Brand(thisObject).Target;

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-srcelement — "The <c>srcElement</c> getter steps are to return
    /// this's target." A second name for the same value, marked <c>// legacy</c> in the IDL and normative
    /// all the same; unlike <c>isTrusted</c> it carries no extended attribute, so it is an ordinary
    /// configurable prototype accessor like the rest.
    /// </summary>
    [JsAccessor("srcElement", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsValue SrcElementGet(JsValue thisObject) => Brand(thisObject).Target;

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-currenttarget
    /// </summary>
    [JsAccessor("currentTarget", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsValue CurrentTargetGet(JsValue thisObject) => Brand(thisObject).CurrentTarget;

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-eventphase
    /// </summary>
    [JsAccessor("eventPhase", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsNumber EventPhaseGet(JsValue thisObject) => JsNumber.Create(Brand(thisObject).EventPhase);

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-bubbles
    /// </summary>
    [JsAccessor("bubbles", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsBoolean BubblesGet(JsValue thisObject) => JsBoolean.Create(Brand(thisObject).Bubbles);

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-cancelable
    /// </summary>
    [JsAccessor("cancelable", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsBoolean CancelableGet(JsValue thisObject) => JsBoolean.Create(Brand(thisObject).Cancelable);

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-returnvalue — "The <c>returnValue</c> getter steps are to
    /// return false if this's canceled flag is set; otherwise true."
    /// </summary>
    [JsAccessor("returnValue", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsBoolean ReturnValueGet(JsValue thisObject) => JsBoolean.Create(!Brand(thisObject).CanceledFlag);

    /// <summary>
    /// The setter half: "set the canceled flag with this if the given value is false; otherwise do nothing".
    /// </summary>
    /// <remarks>
    /// It is <i>set the canceled flag</i> (https://dom.spec.whatwg.org/#set-the-canceled-flag) and not a
    /// write, so this is <c>preventDefault()</c> under another name: a non-cancelable event and a passive
    /// listener both ignore it, and assigning <c>true</c> can never clear a flag already set. The IDL type is
    /// <c>boolean</c>, so the assigned value goes through
    /// https://webidl.spec.whatwg.org/#es-boolean — <i>ToBoolean</i> — rather than being refused, which is why
    /// <c>e.returnValue = 0</c> cancels and <c>e.returnValue = 1</c> does not.
    /// </remarks>
    [JsAccessor("returnValue", AccessorKind.Set, Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsValue ReturnValueSet(JsValue thisObject, JsValue value)
    {
        var ev = Brand(thisObject);
        if (!TypeConverter.ToBoolean(value))
        {
            ev.SetCanceledFlag();
        }

        return Undefined;
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-defaultprevented
    /// </summary>
    [JsAccessor("defaultPrevented", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsBoolean DefaultPreventedGet(JsValue thisObject) => JsBoolean.Create(Brand(thisObject).CanceledFlag);

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-composed
    /// </summary>
    [JsAccessor("composed", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsBoolean ComposedGet(JsValue thisObject) => JsBoolean.Create(Brand(thisObject).Composed);

    /// <summary>
    /// The attribute getter for <c>isTrusted</c> — the one member of the interface that does <b>not</b> live
    /// on this object. https://dom.spec.whatwg.org/#dom-event-istrusted declares it
    /// <c>[LegacyUnforgeable]</c>, so https://webidl.spec.whatwg.org/#es-attributes removes it from the
    /// prototype's attribute set ("Remove from <i>attributes</i> all the attributes that are unforgeable")
    /// and installs it on every instance instead — see <see cref="JsEvent.GetOwnProperty"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// It is nevertheless created here, once per realm, because that is what an attribute getter is: one
    /// function object for the interface rather than one per object that carries it.
    /// <c>dom/events/Event-isTrusted.any.js</c> reads the descriptor off two separate events and requires the
    /// same getter in both, and every event's descriptor is built from this one.
    /// </para>
    /// <para>
    /// Realm-pinned rather than built against whichever realm happens to be running when the first event asks
    /// for it, for the reason the internal <see cref="ClrFunction"/> constructor documents. Its <c>length</c>
    /// is a configurable, non-writable, non-enumerable <c>0</c>, which is what every other member of this
    /// prototype carries.
    /// </para>
    /// </remarks>
    internal Function IsTrustedGetter =>
        _isTrustedGetter ??= ClrFunction.CreateBuiltIn(
            _engine,
            _realm,
            "get isTrusted",
            (thisObject, _) => JsBoolean.Create(Brand(thisObject).IsTrusted),
            length: 0,
            PropertyFlag.Configurable);

    private ClrFunction? _isTrustedGetter;

    /// <summary>
    /// The descriptor every event's own <c>isTrusted</c> is answered with:
    /// <c>{ [[Get]]: <see cref="IsTrustedGetter"/>, [[Set]]: undefined, [[Enumerable]]: true,
    /// [[Configurable]]: false }</c>, per https://webidl.spec.whatwg.org/#es-attributes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// One instance for the realm, shared by every event, so carrying the property costs an event nothing and
    /// reading it allocates nothing either. An accessor descriptor is unwrapped by invoking its getter with
    /// the <i>receiver</i>, so one descriptor answering for every event is exactly right.
    /// </para>
    /// <para>
    /// Sharing is safe because the descriptor is non-configurable and has no setter, which puts it out of
    /// reach of every mutating branch of <c>ObjectInstance.ValidateAndApplyPropertyDescriptor</c>
    /// (https://tc39.es/ecma262/#sec-validateandapplypropertydescriptor): an incoming <c>[[Value]]</c> or
    /// <c>[[Writable]]</c> field makes that descriptor a data one and the data-versus-accessor mismatch is
    /// refused before any write; a differing <c>[[Enumerable]]</c>, or a <c>[[Configurable]]</c> of
    /// <see langword="true"/>, is refused for the same reason, so the only assignments that survive write back
    /// the values already there; and a <c>[[Get]]</c>/<c>[[Set]]</c> field is applied to a <i>copy</i>. It is
    /// the argument the engine already makes process-wide for
    /// <c>PropertyDescriptor.AllForbiddenDescriptor</c>, which every function's <c>length</c> shares.
    /// </para>
    /// </remarks>
    internal PropertyDescriptor IsTrustedDescriptor =>
        _isTrustedDescriptor ??= new GetSetPropertyDescriptor(IsTrustedGetter, set: null, enumerable: true, configurable: false);

    private GetSetPropertyDescriptor? _isTrustedDescriptor;

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-timestamp
    /// </summary>
    [JsAccessor("timeStamp", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsNumber TimeStampGet(JsValue thisObject) => JsNumber.Create(Brand(thisObject).TimeStamp);

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-composedpath — the invocation targets the listener now running
    /// is allowed to see, which for a tree-less dispatch is the single item <c>[target]</c>.
    /// </summary>
    /// <remarks>
    /// A tree-less dispatch keeps no path at all, so the reduction is answered directly rather than by
    /// running the algorithm over a one-item list somebody had to allocate. Over a real path the algorithm is
    /// <see cref="EventDispatch.ComposedPath"/>, closed-tree bookkeeping and all.
    /// </remarks>
    [JsFunction(Name = "composedPath", Length = 0, Flags = PropertyFlag.ConfigurableEnumerableWritable)]
    private JsArray ComposedPath(JsValue thisObject)
    {
        var ev = Brand(thisObject);

        // The algorithm asserts that the current target is an EventTarget, which holds for every listener it
        // can be called from. The path is nevertheless populated for the whole of the walk that builds it, so
        // a host whose `get the parent` runs script could reach here before the first item is invoked; that
        // gets the empty answer rather than a path with a null in it.
        if (ev.Path is { Count: > 0 } path && !ev.CurrentTarget.IsNull())
        {
            return _realm.Intrinsics.Array.CreateArrayFromList(EventDispatch.ComposedPath(ev, path));
        }

        if (!ev.DispatchFlag || ev.CurrentTarget.IsNull())
        {
            return _realm.Intrinsics.Array.ArrayCreate(0);
        }

        return _realm.Intrinsics.Array.CreateArrayFromList(new[] { ev.CurrentTarget });
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-cancelbubble — "The <c>cancelBubble</c> getter steps are to
    /// return true if this's stop propagation flag is set; otherwise false."
    /// </summary>
    /// <remarks>
    /// Marked <c>// legacy</c> in the IDL and normative all the same. It is worth having once dispatch walks
    /// a tree, because it is the only way a script can ask whether propagation has already been stopped.
    /// </remarks>
    [JsAccessor("cancelBubble", Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsBoolean CancelBubbleGet(JsValue thisObject) => JsBoolean.Create(Brand(thisObject).StopPropagationFlag);

    /// <summary>
    /// The setter half: "set this's stop propagation flag if the given value is true; otherwise do nothing".
    /// </summary>
    /// <remarks>
    /// So it is <c>stopPropagation()</c> under another name and, like <c>returnValue</c>, a one-way switch:
    /// <c>e.cancelBubble = false</c> can never restart a propagation a listener stopped. The IDL type is
    /// <c>boolean</c>, so the assigned value goes through https://webidl.spec.whatwg.org/#es-boolean.
    /// </remarks>
    [JsAccessor("cancelBubble", AccessorKind.Set, Flags = PropertyFlag.Configurable | PropertyFlag.Enumerable)]
    private JsValue CancelBubbleSet(JsValue thisObject, JsValue value)
    {
        var ev = Brand(thisObject);
        if (TypeConverter.ToBoolean(value))
        {
            ev.StopPropagationFlag = true;
        }

        return Undefined;
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-stoppropagation
    /// </summary>
    [JsFunction(Name = "stopPropagation", Length = 0, Flags = PropertyFlag.ConfigurableEnumerableWritable)]
    private JsValue StopPropagation(JsValue thisObject)
    {
        Brand(thisObject).StopPropagationFlag = true;
        return Undefined;
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-stopimmediatepropagation
    /// </summary>
    [JsFunction(Name = "stopImmediatePropagation", Length = 0, Flags = PropertyFlag.ConfigurableEnumerableWritable)]
    private JsValue StopImmediatePropagation(JsValue thisObject)
    {
        var ev = Brand(thisObject);
        ev.StopPropagationFlag = true;
        ev.StopImmediatePropagationFlag = true;
        return Undefined;
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-preventdefault
    /// </summary>
    [JsFunction(Name = "preventDefault", Length = 0, Flags = PropertyFlag.ConfigurableEnumerableWritable)]
    private JsValue PreventDefault(JsValue thisObject)
    {
        Brand(thisObject).SetCanceledFlag();
        return Undefined;
    }

    /// <summary>
    /// https://dom.spec.whatwg.org/#dom-event-initevent — "If this's dispatch flag is set, then return.
    /// Initialize this with <i>type</i>, <i>bubbles</i>, and <i>cancelable</i>."
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>length</c> is 1 because WebIDL counts required arguments and the two booleans are optional with an
    /// IDL default of <c>false</c>. They are <c>boolean</c>s rather than anything stricter, so an omitted or
    /// odd argument is coerced by <i>ToBoolean</i> rather than refused, and <c>type</c> is a
    /// <c>DOMString</c>, so anything at all is stringified.
    /// </para>
    /// <para>
    /// Step 1 is what stops a listener re-initializing the very event it is being handed: the dispatch flag is
    /// set for the whole of <c>dispatchEvent</c>, so the call is a silent no-op there rather than an error.
    /// </para>
    /// <para>
    /// The required argument is checked <b>before</b> the dispatch flag, because WebIDL's arity error is
    /// raised while the arguments are being converted and knows nothing about what the receiver is doing:
    /// <c>initEvent()</c> is a <c>TypeError</c> even for an event a dispatch has in flight. Passing an
    /// explicit <c>undefined</c> is not the same call — the member exists, so it stringifies.
    /// </para>
    /// </remarks>
    [JsFunction(Name = "initEvent", Length = 1, Flags = PropertyFlag.ConfigurableEnumerableWritable)]
    private JsValue InitEvent(JsValue thisObject, JsCallArguments arguments)
    {
        var ev = Brand(thisObject);
        EventTargetArguments.RequireArguments(_realm, arguments, 1, "initEvent", "Event");

        if (ev.DispatchFlag)
        {
            return Undefined;
        }

        ev.InitializeEvent(
            TypeConverter.ToJsString(arguments.At(0)),
            TypeConverter.ToBoolean(arguments.At(1)),
            TypeConverter.ToBoolean(arguments.At(2)));

        return Undefined;
    }

    /// <summary>
    /// The WebIDL brand check every member performs: a receiver that is not a platform object implementing the
    /// interface raises a <c>TypeError</c>.
    /// </summary>
    private JsEvent Brand(JsValue thisObject)
    {
        if (thisObject is JsEvent ev)
        {
            return ev;
        }

        Throw.TypeError(_realm, "Illegal invocation: receiver is not an Event");
        return null!;
    }
}
#endif
