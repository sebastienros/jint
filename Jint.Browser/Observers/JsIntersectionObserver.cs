using System.Globalization;
using Jint.HtmlParser;
using Jint.Browser.Dom;
using Jint.Browser.Runtime;
using Jint.Native;
using Jint.Native.Object;
using Jint.Native.Promise;
using Jint.Runtime;

namespace Jint.Browser.Observers;

/// <summary>
/// An <c>IntersectionObserver</c> with no viewport to intersect against: every target it is given is reported
/// once, fully intersecting.
/// </summary>
/// <remarks>
/// <para>
/// <b>This is a stub, and the shape of the lie is the point.</b>
/// <a href="https://w3c.github.io/IntersectionObserver/">Intersection Observer</a> is a layout question, and
/// there is no layout. The two possible answers are "never intersecting", which stops every lazy-loading list,
/// infinite scroller and reveal-on-scroll animation on the web dead, and "always intersecting", which loads
/// everything at once — which is what a headless agent reading a page wants anyway. So each observed target
/// gets exactly one entry, with <c>isIntersecting: true</c> and <c>intersectionRatio: 1</c>, delivered as a
/// task after <c>observe()</c> returns; nothing is reported afterwards, because with no layout nothing can
/// change.
/// </para>
/// <para>
/// <c>root</c>, <c>rootMargin</c>, <c>scrollMargin</c>, <c>thresholds</c> and v2's <c>delay</c> and
/// <c>trackVisibility</c> are converted, validated and reflected as headless Chromium does, because a page
/// reads them back and because a wrong value is a page bug worth reporting. They have no effect on what is delivered. The rectangles are
/// the flat boxes that <c>getBoundingClientRect</c> answers (<see cref="Layout.DomRects"/>).
/// </para>
/// </remarks>
internal sealed class JsIntersectionObserver : ObjectInstance
{
    private readonly PageRuntime _runtime;
    private readonly ICallable _callback;
    private readonly List<Node> _targets = [];
    private readonly List<JsIntersectionObserverEntry> _queue = [];
    private readonly ObjectInstance _entryPrototype;
    private bool _scheduled;

    internal JsIntersectionObserver(
        PageRuntime runtime,
        ObjectInstance prototype,
        ObjectInstance entryPrototype,
        ICallable callback,
        IntersectionObserverOptions options)
        : base(runtime.Engine)
    {
        _runtime = runtime;
        _callback = callback;
        _entryPrototype = entryPrototype;
        Root = options.Root;
        RootMargin = options.RootMargin;
        ScrollMargin = options.ScrollMargin;
        Thresholds = options.Thresholds;
        Delay = options.Delay;
        TrackVisibility = options.TrackVisibility;
        Prototype = prototype;
    }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-root.</summary>
    internal JsValue Root { get; }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-rootmargin, serialized.</summary>
    internal string RootMargin { get; }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-scrollmargin, serialized.</summary>
    internal string ScrollMargin { get; }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-thresholds, sorted.</summary>
    internal double[] Thresholds { get; }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-delay (v2), truncated.</summary>
    internal double Delay { get; }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-trackvisibility (v2).</summary>
    internal bool TrackVisibility { get; }

    /// <inheritdoc />
    public override string ToString() => "[object IntersectionObserver]";

    /// <summary>The receiver check every member of the interface starts with.</summary>
    internal static JsIntersectionObserver Brand(JsValue thisObject, string member)
        => ObserverGeometry.Brand<JsIntersectionObserver>(thisObject, "IntersectionObserver", member);

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-observe.</summary>
    internal JsValue Observe(JsValue[] arguments)
    {
        var target = Target(arguments, "observe");

        if (_targets.Contains(target))
        {
            return JsValue.Undefined;
        }

        _targets.Add(target);
        _queue.Add(new JsIntersectionObserverEntry(_runtime, _entryPrototype, target));
        Schedule();
        return JsValue.Undefined;
    }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-unobserve.</summary>
    internal JsValue Unobserve(JsValue[] arguments)
    {
        var target = Target(arguments, "unobserve");
        _targets.Remove(target);
        _queue.RemoveAll(entry => ReferenceEquals(entry.Node, target));
        return JsValue.Undefined;
    }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-disconnect.</summary>
    internal JsValue Disconnect()
    {
        _targets.Clear();
        _queue.Clear();
        return JsValue.Undefined;
    }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-takerecords.</summary>
    internal JsValue TakeRecords() => Drain();

    private void Schedule()
    {
        if (_scheduled)
        {
            return;
        }

        _scheduled = true;
        ObserverTask.Post(_runtime, Deliver);
    }

    private void Deliver()
    {
        _scheduled = false;

        if (_queue.Count == 0)
        {
            return;
        }

        var entries = Drain();

        try
        {
            _callback.Call(this, [entries, this]);
        }
        catch (JavaScriptException exception)
        {
            _runtime.Recorder.Add(
                PageErrorKind.UncaughtCallbackError,
                PageRecorder.Diagnostics.Describe(exception.Error, exception),
                "IntersectionObserver");
        }
    }

    private JsArray Drain()
    {
        var values = new JsValue[_queue.Count];
        for (var i = 0; i < _queue.Count; i++)
        {
            values[i] = _queue[i];
        }

        _queue.Clear();
        return _runtime.Engine._mainRealm.Intrinsics.Array.ConstructFast(values);
    }

    private Element Target(JsValue[] arguments, string member)
    {
        if (arguments.At(0) is IDomWrapper { DomTarget: Element element })
        {
            return element;
        }

        Throw.TypeError(
            _runtime.Engine._mainRealm,
            "Failed to execute '" + member + "' on 'IntersectionObserver': parameter 1 is not of type 'Element'.");
        return null!;
    }

    /// <summary>
    /// https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-intersectionobserver — the
    /// options dictionary, converted and then validated by the constructor's steps.
    /// </summary>
    /// <remarks>
    /// WebIDL converts the dictionary first (https://webidl.spec.whatwg.org/#es-dictionary), reading and converting
    /// each member in lexicographic order: <c>delay</c>, <c>root</c>, <c>rootMargin</c>, <c>scrollMargin</c>,
    /// <c>threshold</c>, <c>trackVisibility</c>. Only then do the constructor's checks run, in the order headless
    /// Chromium runs them: the v2 <c>trackVisibility</c>/<c>delay</c> check, the two margin parses, the threshold range.
    /// </remarks>
    internal static IntersectionObserverOptions ReadOptions(Engine engine, JsValue value)
    {
        var realm = engine._mainRealm;
        var options = value as ObjectInstance;

        // https://webidl.spec.whatwg.org/#es-dictionary step 1: only undefined, null or an object converts.
        if (options is null && !value.IsNullOrUndefined())
        {
            Throw.TypeError(realm, "Failed to construct 'IntersectionObserver': The provided value is not of type 'IntersectionObserverInit'.");
        }

        var delay = ConvertDelay(realm, options?.Get("delay"));

        var root = options?.Get("root") ?? JsValue.Undefined;
        if (root.IsUndefined())
        {
            root = JsValue.Null;
        }
        else if (!root.IsNull() && root is not IDomWrapper { DomTarget: Element or Document })
        {
            Throw.TypeError(realm, "Failed to construct 'IntersectionObserver': member root is not of type Element or Document.");
        }

        var rootMargin = ConvertMargin(options?.Get("rootMargin"));
        var scrollMargin = ConvertMargin(options?.Get("scrollMargin"));

        // threshold is iterated, and a non-finite one refused, as part of the conversion: before any check below.
        var thresholds = ConvertThreshold(realm, options?.Get("threshold"));
        var trackVisibility = options?.Get("trackVisibility") is { } track && TypeConverter.ToBoolean(track);

        // https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-intersectionobserver (v2): visibility
        // tracking is only offered to an observer that accepts being told about it at most every 100ms.
        if (trackVisibility && delay < 100)
        {
            var error = realm.Intrinsics.DomException.CreateException(
                Jint.WebApi.DomException.DomExceptionNames.NotSupported,
                "Failed to construct 'IntersectionObserver': To enable the 'trackVisibility' option, you must also use a 'delay' option with a value of at least 100.");
            Throw.JavaScriptException(engine, error, engine.GetLastSyntaxElement()?.Location ?? default);
        }

        return new IntersectionObserverOptions(
            root,
            SerializeMargin(engine, "rootMargin", rootMargin),
            SerializeMargin(engine, "scrollMargin", scrollMargin),
            CheckThresholds(realm, thresholds),
            delay,
            trackVisibility);
    }

    /// <summary>A <c>DOMString</c> margin member, defaulting to <c>"0px"</c>.</summary>
    private static string ConvertMargin(JsValue? value)
        => value is null || value.IsUndefined() ? "0px" : TypeConverter.ToString(value);

    /// <summary>
    /// <c>delay</c>. The v2 draft declares it a <c>long</c>; Chromium, which is what pages run against, converts it
    /// as a restricted <c>double</c> (a non-finite value is a <c>TypeError</c>) and keeps it as a 64-bit integer, so
    /// it is truncated toward zero, saturated, and never wraps the way <c>long</c>'s modulo conversion would.
    /// </summary>
    private static double ConvertDelay(Realm realm, JsValue? value)
    {
        if (value is null || value.IsUndefined())
        {
            return 0;
        }

        var number = TypeConverter.ToNumber(value);

        if (!double.IsFinite(number))
        {
            Throw.TypeError(
                realm,
                "Failed to construct 'IntersectionObserver': Failed to read the 'delay' property from 'IntersectionObserverInit': The provided double value is non-finite.");
        }

        // + 0 turns a truncated -0 into the 0 a 64-bit integer reads back as.
        return Math.Clamp(Math.Truncate(number), long.MinValue, long.MaxValue) + 0;
    }

    /// <summary>
    /// The margin is one to four <c>&lt;length-percentage&gt;</c> components, serialized back as four. Only
    /// <c>px</c> and <c>%</c> are units a margin may carry, and a zero may be written bare.
    /// </summary>
    private static string SerializeMargin(Engine engine, string member, string margin)
    {
        var parts = margin.Split((char[]?) null, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length is 0 or > 4)
        {
            BadMargin(engine, member + " must be one to four length or percentage components");
        }

        // CSS's one-to-four shorthand expansion, in the order top, right, bottom, left.
        var components = new string[4];
        for (var i = 0; i < 4; i++)
        {
            var source = parts.Length switch
            {
                1 => 0,
                2 => i % 2,
                3 => i == 3 ? 1 : i,
                _ => i,
            };

            components[i] = Component(engine, member, parts[source]);
        }

        return string.Join(" ", components);
    }

    private static string Component(Engine engine, string member, string part)
    {
        var value = part;
        var unit = "px";

        if (value.EndsWith('%'))
        {
            unit = "%";
            value = value[..^1];
        }
        else if (value.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            value = value[..^2];
        }

        if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            BadMargin(engine, member + " component '" + part + "' is not a length or a percentage");
        }

        return number.ToString("0.####", CultureInfo.InvariantCulture) + unit;
    }

    /// <summary>
    /// A malformed <c>rootMargin</c> or <c>scrollMargin</c> is a <c>SyntaxError</c> <c>DOMException</c> rather than a
    /// <c>TypeError</c>: the value crossed WebIDL's <c>DOMString</c> conversion cleanly and failed the
    /// interface's own parse, which is the distinction the two error types carry.
    /// </summary>
    private static void BadMargin(Engine engine, string what)
    {
        var error = engine._mainRealm.Intrinsics.DomException.CreateException(
            Jint.WebApi.DomException.DomExceptionNames.Syntax,
            "Failed to construct 'IntersectionObserver': " + what + ".");

        Throw.JavaScriptException(engine, error, engine.GetLastSyntaxElement()?.Location ?? default);
    }

    /// <summary>
    /// <c>threshold</c>, a <c>(double or sequence&lt;double&gt;)</c> defaulting to 0, converted as WebIDL converts a
    /// union (https://webidl.spec.whatwg.org/#es-union): an object whose <c>@@iterator</c> one
    /// <a href="https://tc39.es/ecma262/#sec-getmethod">GetMethod</a> finds takes the sequence arm, created from that
    /// method (https://webidl.spec.whatwg.org/#create-sequence-from-iterable), and everything else takes the
    /// <c>double</c> arm, so <c>{ valueOf() { return 0.5; } }</c> is 0.5 and an array-like object is NaN. Nothing is
    /// read through <c>length</c>.
    /// </summary>
    private static List<double> ConvertThreshold(Realm realm, JsValue? value)
    {
        var thresholds = new List<double>();

        if (value is null || value.IsUndefined())
        {
            thresholds.Add(0);
            return thresholds;
        }

        if (value is ObjectInstance instance && instance.GetMethod(Native.Symbol.GlobalSymbolRegistry.Iterator) is { } method)
        {
            var iterator = value.GetIterator(realm, method: method);

            Exception? interruption = null;
            try
            {
                while (iterator.TryIteratorStepValue(out var item))
                {
                    thresholds.Add(Threshold(realm, item));
                }
            }
            catch (Exception e) when (Interruption.Note(e, out interruption))
            {
                throw;
            }
            finally
            {
                // A threshold whose conversion threw closes the iterator; a step that threw left the record done
                // (sebastienros/jint#4431).
                iterator.CloseIfNotDone(CompletionType.Throw, interruption);
            }
        }
        else
        {
            thresholds.Add(Threshold(realm, value));
        }

        return thresholds;
    }

    /// <summary>
    /// One threshold, a WebIDL <c>double</c> (https://webidl.spec.whatwg.org/#es-double), which is restricted: a
    /// non-finite value is a <c>TypeError</c> of the conversion, not the constructor's <c>RangeError</c>.
    /// </summary>
    private static double Threshold(Realm realm, JsValue value)
    {
        var number = TypeConverter.ToNumber(value);

        if (!double.IsFinite(number))
        {
            Throw.TypeError(
                realm,
                "Failed to construct 'IntersectionObserver': Failed to read the 'threshold' property from 'IntersectionObserverInit': The provided double value is non-finite.");
        }

        return number;
    }

    /// <summary>
    /// The constructor's steps 5 to 8 (https://w3c.github.io/IntersectionObserver/#dom-intersectionobserver-intersectionobserver):
    /// a value outside [0, 1] is a <c>RangeError</c>, the list is sorted, and an empty one becomes « 0 ».
    /// </summary>
    private static double[] CheckThresholds(Realm realm, List<double> thresholds)
    {
        foreach (var threshold in thresholds)
        {
            if (threshold is < 0 or > 1)
            {
                Throw.RangeError(realm, "Failed to construct 'IntersectionObserver': Threshold values must be numbers between 0 and 1.");
            }
        }

        thresholds.Sort();

        if (thresholds.Count == 0)
        {
            thresholds.Add(0);
        }

        return [.. thresholds];
    }
}

/// <summary>The converted and validated <c>IntersectionObserverInit</c>.</summary>
internal readonly record struct IntersectionObserverOptions(
    JsValue Root,
    string RootMargin,
    string ScrollMargin,
    double[] Thresholds,
    double Delay,
    bool TrackVisibility);

/// <summary>
/// One <c>IntersectionObserverEntry</c>: the target, the moment it was reported, and its rectangles in the
/// flat box model.
/// </summary>
internal sealed class JsIntersectionObserverEntry : ObjectInstance
{
    private readonly PageRuntime _runtime;

    internal JsIntersectionObserverEntry(PageRuntime runtime, ObjectInstance prototype, Node node)
        : base(runtime.Engine)
    {
        _runtime = runtime;
        Node = node;
        Time = runtime.Now;
        Prototype = prototype;
    }

    /// <summary>The element this entry reports on.</summary>
    internal Node Node { get; }

    /// <summary>https://w3c.github.io/IntersectionObserver/#dom-intersectionobserverentry-time.</summary>
    internal double Time { get; }

    /// <summary>The wrapper for <see cref="Node"/>, which is what <c>entry.target</c> answers.</summary>
    internal JsValue TargetValue => _runtime.Dom.WrapNode(Node);

    /// <summary>
    /// The target's own box, from the flat layout. A fresh object each time; a page may keep or mutate the
    /// one it is given.
    /// </summary>
    internal JsValue Rect()
    {
        var box = Node is Element element ? _runtime.Layout.ClientBoxOf(element) : null;
        return Layout.DomRects.Of(_runtime.Dom, box ?? Layout.FlatBox.Empty, readOnly: true);
    }

    /// <summary>
    /// https://w3c.github.io/IntersectionObserver/#dom-intersectionobserverentry-rootbounds — the viewport.
    /// </summary>
    /// <remarks>
    /// The root is always the viewport here: an observer given an explicit <c>root</c> element records it,
    /// validates it and intersects against nothing, which is the stub this class already documents.
    /// </remarks>
    internal JsValue RootBounds()
    {
        var viewport = _runtime.Viewport;
        return Layout.DomRects.Of(_runtime.Dom, new Layout.FlatBox(0, 0, viewport.Width, viewport.Height), readOnly: true);
    }

    /// <inheritdoc />
    public override string ToString() => "[object IntersectionObserverEntry]";

    /// <summary>The receiver check every member of the interface starts with.</summary>
    internal static JsIntersectionObserverEntry Brand(JsValue thisObject, string member)
        => ObserverGeometry.Brand<JsIntersectionObserverEntry>(thisObject, "IntersectionObserverEntry", member);
}
